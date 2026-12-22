// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PostgreSqlMcp.Verify;

/// <summary>Opening a connection is retried once after a transient failure; a permanent failure and a sent statement are not.</summary>
internal static class ConnectionRetryChecks
{
    // The call selects this database. The server's startup privilege check connects to the profile's own database instead, so
    // the proxy can tell the two apart and script only the call.
    private const string Database = "tenant_b";
    private const string Reset = "reset";
    private const string Forward = "forward";
    // Forwards until the client sends this text, passes it on to PostgreSQL and then drops the connection.
    private const string BreakAt = "break_after_sending";

    public static async Task RunAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture, string settings)
    {
        await VerifyAsync([Reset, Forward], connections: 2);
        await VerifyAsync(["57P03", Forward], connections: 2);
        await VerifyAsync(["53300", Forward], connections: 2);
        await VerifyAsync(["57P03", "57P03", Forward], connections: 2, "postgresql_error", "57P03");
        await VerifyAsync([Reset, Reset, Forward], connections: 2, "connection_error");
        await VerifyAsync(["28P01", Forward], connections: 1, "postgresql_error", "28P01");
        await VerifyAsync(["3D000", Forward], connections: 1, "postgresql_error", "3D000");
        await VerifyAsync([BreakAt, Forward], connections: 1, "connection_error");
        // The retry stays inside the call's deadline of one second: the second attempt gets no answer.
        await VerifyAsync(["57P03", "silent"], connections: 2, "timeout", queryTimeout: 1);
        Console.WriteLine("PASS one retry of a transient connection failure, none of a permanent failure or a sent statement");

        async Task VerifyAsync(string[] script, int connections, string? code = null, string? state = null, int queryTimeout = 3)
        {
            using var proxy = new ScriptedProxy(fixture.Port, script);
            var configured = new Dictionary<string, string>(environment)
            {
                ["POSTGRES_QUERY_TIMEOUT"] = queryTimeout.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new
                {
                    // Npgsql connects again at once without GSS or TLS after any failure; without both, one open is one connection.
                    p = $"Host=127.0.0.1;Port={proxy.Port};{settings};SSL Mode=Disable;GSS Encryption Mode=Disable"
                })
            };
            await using McpClient client = await McpClient.StartAsync(command, configured);
            var arguments = new { database = Database, target = "p", sql = $"SELECT '{BreakAt}'" };
            long start = Stopwatch.GetTimestamp();
            if (code is null) await client.OkAsync("execute_sql", arguments);
            else await client.FailsAsync("execute_sql", arguments, code, state);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            string scenario = string.Join(", ", script);
            Check.That(proxy.Connections == connections, $"[{scenario}] The call opened {proxy.Connections} connections; expected {connections}.");
            Check.That(elapsed < TimeSpan.FromSeconds(queryTimeout + 1.5), $"[{scenario}] The call took {elapsed.TotalMilliseconds:F0} ms, beyond its deadline.");
            await client.StopAsync();
        }
    }

    /// <summary>
    /// Plays one scripted behavior per connection to <see cref="Database"/> in front of the fixture and forwards the others.
    /// A five-character entry is an SQLSTATE to refuse with.
    /// </summary>
    private sealed class ScriptedProxy : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly int target;
        private int connections;

        public ScriptedProxy(int target, string[] script)
        {
            this.target = target;
            listener.Start();
            _ = AcceptAsync(script);
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref connections);

        public void Dispose()
        {
            stop.Cancel();
            listener.Dispose();
            stop.Dispose();
        }

        private async Task AcceptAsync(string[] script)
        {
            CancellationToken ct = stop.Token;
            try
            {
                while (true)
                {
                    Socket client = await listener.AcceptSocketAsync(ct);
                    _ = PlayAsync(client, script, ct);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task PlayAsync(Socket client, string[] script, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await using var stream = new NetworkStream(client);
                    byte[] startup = new byte[4];
                    await stream.ReadExactlyAsync(startup, ct);
                    int length = BinaryPrimitives.ReadInt32BigEndian(startup);
                    Array.Resize(ref startup, length);
                    await stream.ReadExactlyAsync(startup.AsMemory(4), ct);
                    string behavior = Forward;
                    if (startup.AsSpan().IndexOf(Encoding.ASCII.GetBytes($"\0{Database}\0")) >= 0)
                    {
                        int index = Interlocked.Increment(ref connections) - 1;
                        behavior = index < script.Length ? script[index] : Reset;
                    }
                    // Closing with a zero linger time sends a reset instead of an orderly end.
                    if (behavior is Reset or BreakAt) client.LingerState = new LingerOption(true, 0);
                    if (behavior is Forward or BreakAt) await ForwardAsync(stream, startup, behavior == BreakAt, ct);
                    else if (behavior == "silent") await Task.Delay(Timeout.Infinite, ct);
                    else if (behavior != Reset) await RefuseAsync(stream, behavior, ct);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException or ObjectDisposedException) { }
            }
        }

        private static async Task RefuseAsync(NetworkStream stream, string sqlState, CancellationToken ct)
        {
            byte[] fields = Encoding.ASCII.GetBytes($"SFATAL\0VFATAL\0C{sqlState}\0Mscripted refusal\0\0");
            byte[] message = new byte[5 + fields.Length];
            message[0] = (byte)'E';
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), 4 + fields.Length);
            fields.CopyTo(message, 5);
            await stream.WriteAsync(message, ct);
            stream.Socket.Shutdown(SocketShutdown.Send);
            await stream.CopyToAsync(Stream.Null, ct);
        }

        private async Task ForwardAsync(NetworkStream fromClient, byte[] startup, bool breakAtMarker, CancellationToken ct)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var server = new TcpClient();
            await server.ConnectAsync(IPAddress.Loopback, target, ct);
            await using NetworkStream toServer = server.GetStream();
            await toServer.WriteAsync(startup, ct);
            await Task.WhenAll(SendAsync(), toServer.CopyToAsync(fromClient, ended.Token));

            async Task SendAsync()
            {
                byte[] buffer = new byte[8192];
                int read;
                while ((read = await fromClient.ReadAsync(buffer, ended.Token)) > 0)
                {
                    await toServer.WriteAsync(buffer.AsMemory(0, read), ended.Token);
                    if (breakAtMarker && buffer.AsSpan(0, read).IndexOf(Encoding.ASCII.GetBytes(BreakAt)) >= 0)
                    {
                        await ended.CancelAsync();
                        return;
                    }
                }
                server.Client.Shutdown(SocketShutdown.Send);
            }
        }
    }
}
