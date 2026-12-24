// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace PostgreSqlMcp.Core.Tests;

/// <summary>Keeps <c>--help</c> and <see cref="ServerOptionsParser"/> in step, in both directions.</summary>
public sealed partial class HelpTextTests
{
    [Fact]
    public void Help_lists_exactly_the_accepted_options()
    {
        // The last three are answered by the executable before the parser runs.
        IEnumerable<string> accepted = [.. ServerOptionsParser.Flags, .. ServerOptionsParser.ValueOptions,
            HelpText.HelpOption, HelpText.ShortHelpOption, HelpText.VersionOption];

        Assert.Equal(accepted.Order(StringComparer.Ordinal), Mentioned(OptionName()));
    }

    [Fact]
    public void Help_lists_exactly_the_environment_variables_the_parser_reads()
    {
        var read = new HashSet<string>(StringComparer.Ordinal);

        // With only a connection string set, the parser reaches every variable it knows.
        ServerOptions.Parse([], name =>
        {
            read.Add(name);
            return name == "POSTGRES_CONNECTION_STRING" ? "Host=db.example.test" : null;
        });

        Assert.Equal(read.Order(StringComparer.Ordinal), Mentioned(VariableName()));
    }

    private static IEnumerable<string> Mentioned(Regex name) =>
        name.Matches(HelpText.Text).Select(static match => match.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<![\w-])(--[a-z]+(-[a-z]+)*|-[a-z])(?![\w-])")]
    private static partial Regex OptionName();

    [GeneratedRegex("POSTGRES_[A-Z]+(_[A-Z]+)*")]
    private static partial Regex VariableName();
}
