// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;

namespace PostgreSqlMcp.Core.Tests;

/// <summary>
/// Sharing, eviction, waiting and disposal of connection pools. Creating a pool opens no connection, so no server is needed.
/// The registry keeps 256 / PoolSize pools, which makes a cache of one or two pools possible here.
/// </summary>
public sealed class DatabaseRegistryLeaseTests : IAsyncDisposable
{
    // Only a broken registry reaches this; it turns a lost wake-up into a failure instead of a hung run.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly List<DatabaseRegistry.SourceEntry> _held = [];
    private DatabaseRegistry? _registry;

    private DatabaseRegistry Registry(int pools, string[]? allowed = null) => _registry = new(new ServerOptions
    {
        Targets = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["primary"] = "Host=db.example.test;Username=reader;Database=a"
        }),
        AllowedDatabases = allowed,
        PoolSize = 256 / pools
    });

    private async Task<DatabaseRegistry.SourceEntry> AcquireAsync(string database, CancellationToken? ct = null)
    {
        DatabaseRegistry registry = _registry!;
        DatabaseRegistry.SourceEntry entry = await registry.AcquireAsync(registry.Resolve(database, null, out _), ct ?? TestContext.Current.CancellationToken);
        _held.Add(entry);
        return entry;
    }

    private async Task ReleaseAsync(DatabaseRegistry.SourceEntry entry)
    {
        _held.Remove(entry);
        await _registry!.ReleaseAsync(entry);
    }

    // Disposal waits for every lease, so a failed assertion must not leave one behind.
    public async ValueTask DisposeAsync()
    {
        if (_registry is null) return;
        Task disposal = _registry.DisposeAsync().AsTask();
        foreach (DatabaseRegistry.SourceEntry entry in _held)
            await _registry.ReleaseAsync(entry);
        await disposal.WaitAsync(Limit);
    }

    // With a canceled token nothing reaches the network: a closed pool reports that it is disposed, an open one the cancellation.
    private static async Task<bool> IsClosedAsync(DatabaseRegistry.SourceEntry entry)
    {
        Exception? failure = await Record.ExceptionAsync(async () => await entry.Source.OpenConnectionAsync(new CancellationToken(canceled: true)));
        if (failure is ObjectDisposedException) return true;
        Assert.IsType<OperationCanceledException>(failure, exactMatch: false);
        return false;
    }

    [Fact]
    public async Task Calls_for_the_same_database_share_a_pool_and_other_databases_do_not()
    {
        Registry(pools: 2);

        DatabaseRegistry.SourceEntry first = await AcquireAsync("a");
        DatabaseRegistry.SourceEntry second = await AcquireAsync("a");
        DatabaseRegistry.SourceEntry other = await AcquireAsync("b");

        Assert.Same(first, second);
        Assert.NotSame(first, other);
    }

    [Fact]
    public async Task A_full_cache_closes_the_least_recently_used_idle_pool()
    {
        Registry(pools: 2);
        DatabaseRegistry.SourceEntry a = await AcquireAsync("a");
        await ReleaseAsync(a);
        DatabaseRegistry.SourceEntry b = await AcquireAsync("b");
        await ReleaseAsync(b);
        // Using a again makes b the oldest, although a was created first.
        await ReleaseAsync(await AcquireAsync("a"));

        await AcquireAsync("c");

        Assert.True(await IsClosedAsync(b));
        Assert.False(await IsClosedAsync(a));
        Assert.Same(a, await AcquireAsync("a"));
    }

    [Fact]
    public async Task A_pool_in_use_is_never_closed_even_when_it_is_the_oldest()
    {
        Registry(pools: 2);
        DatabaseRegistry.SourceEntry busy = await AcquireAsync("a");
        DatabaseRegistry.SourceEntry idle = await AcquireAsync("b");
        await ReleaseAsync(idle);

        await AcquireAsync("c");

        Assert.False(await IsClosedAsync(busy));
        Assert.True(await IsClosedAsync(idle));
    }

    [Fact]
    public async Task When_every_pool_is_in_use_a_call_waits_until_the_last_user_releases_one()
    {
        Registry(pools: 1);
        DatabaseRegistry.SourceEntry busy = await AcquireAsync("a");
        await AcquireAsync("a");

        Task<DatabaseRegistry.SourceEntry> waiting = AcquireAsync("b");
        await ReleaseAsync(busy);
        Assert.False(waiting.IsCompleted);
        Assert.False(await IsClosedAsync(busy));
        await ReleaseAsync(busy);

        DatabaseRegistry.SourceEntry next = await waiting.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal("b", next.Selection.Database);
        Assert.True(await IsClosedAsync(busy));
    }

    [Fact]
    public async Task A_canceled_wait_ends_and_leaves_the_registry_usable()
    {
        Registry(pools: 1);
        DatabaseRegistry.SourceEntry busy = await AcquireAsync("a");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<DatabaseRegistry.SourceEntry> waiting = AcquireAsync("b", deadline.Token);
        await deadline.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await ReleaseAsync(busy);
        Assert.Equal("b", (await AcquireAsync("b")).Selection.Database);
    }

    [Fact]
    public async Task Disposal_refuses_new_and_waiting_calls_but_lets_the_running_one_finish()
    {
        DatabaseRegistry registry = Registry(pools: 1);
        DatabaseRegistry.SourceEntry busy = await AcquireAsync("a");
        Task<DatabaseRegistry.SourceEntry> waiting = AcquireAsync("b");

        Task disposal = registry.DisposeAsync().AsTask();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => AcquireAsync("a"));
        Assert.False(disposal.IsCompleted);
        Assert.False(await IsClosedAsync(busy));
        await ReleaseAsync(busy);
        await disposal.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(await IsClosedAsync(busy));
    }

    [Fact]
    public async Task A_pool_for_a_database_outside_the_lock_is_refused_even_without_name_resolution()
    {
        DatabaseRegistry registry = Registry(pools: 1, allowed: ["a"]);
        DatabaseRegistry.DatabaseSelection outside = registry.Resolve("a", null, out _) with { Database = "b" };

        ToolException ex = await Assert.ThrowsAsync<ToolException>(() => registry.AcquireAsync(outside, TestContext.Current.CancellationToken).AsTask());

        Assert.Equal("invalid_target", ex.Code);
    }
}
