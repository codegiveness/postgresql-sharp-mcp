// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Core;

// PostgreSQL's lexical classes, not .NET's Unicode categories: every byte >= 0x80 is an identifier character, so every non-ASCII
// UTF-16 unit is one too (both halves of a surrogate pair included), and only the ASCII characters below separate tokens.
internal static class SqlCharacters
{
    public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v';

    public static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c >= 0x80;

    public static bool IsNamePart(char c) => IsNameStart(c) || char.IsAsciiDigit(c) || c == '$';

    // A dollar-quote tag follows the name rules, but the next '$' ends it.
    public static bool IsTagPart(char c) => c != '$' && IsNamePart(c);
}
