// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text;

namespace PostgreSqlMcp.Core;

/// <summary>A table or view exactly as the statement names it, after PostgreSQL's identifier folding.</summary>
internal sealed record RelationName(string? Schema, string Name)
{
    public string Quoted => Schema is null ? Quote(Name) : Quote(Schema) + "." + Quote(Name);

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

/// <summary>The wrong column and the relations it can belong to.</summary>
internal sealed record ColumnReference(string Column, IReadOnlyList<RelationName> Relations);

/// <summary>
/// Finds which relations a name at an error position can belong to. It reads only FROM lists, DML targets, WITH lists and
/// nesting, and only of statements PostgreSQL has already parsed. Anything it does not fully understand makes it return
/// null: a caller may show no names, but never the names of a relation that was only guessed.
/// </summary>
internal sealed class StatementNames
{
    private const int MaxDepth = 64;
    private const int MaxIdentifierBytes = 63;

    private enum Kind { Word, Quoted, Symbol, Other }

    private readonly record struct Token(Kind Kind, int Start, string Text)
    {
        public bool IsName => Kind is Kind.Word or Kind.Quoted;
    }

    // Relation is null for a source whose columns are not a relation's own: subquery, CTE, function or renamed columns.
    private sealed record Source(string? Name, bool Aliased, RelationName? Relation);

    private sealed class Scope(Scope? parent)
    {
        public Scope? Parent { get; } = parent;
        public List<Source> Sources { get; } = [];
        public RelationName? UpdateTarget { get; set; }
        public int UpdateSetEnd { get; set; }
    }

    private readonly List<Token> _tokens = [];
    private readonly HashSet<string> _ctes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, RelationName> _relations = [];
    private int[] _close = [];
    private readonly Scope?[] _scopes = [];
    private bool _failed;

    private StatementNames(string sql)
    {
        _failed = !Tokenize(sql) || !MatchBrackets();
        if (_failed) return;
        _scopes = new Scope?[_tokens.Count];
        Statement();
    }

    /// <summary>Relations the column at the 1-based code-point <paramref name="position"/> can belong to, or null when that is not certain.</summary>
    public static ColumnReference? FindColumn(string sql, int position)
    {
        var names = new StatementNames(sql);
        int token = names.TokenAt(sql, position);
        return token < 0 ? null : names.Column(token);
    }

    /// <summary>The relation named at the 1-based code-point <paramref name="position"/>, or null when no relation reference starts there.</summary>
    public static RelationName? FindRelation(string sql, int position)
    {
        var names = new StatementNames(sql);
        int token = names.TokenAt(sql, position);
        return token < 0 ? null : names._relations.GetValueOrDefault(token);
    }

    private int TokenAt(string sql, int position)
    {
        if (_failed) return -1;
        // PostgreSQL counts code points; tokens are at UTF-16 offsets.
        int offset = 0;
        for (int i = 1; i < position && offset < sql.Length; i++)
            offset += char.IsSurrogatePair(sql, offset) ? 2 : 1;
        int index = _tokens.FindIndex(token => token.Start == offset);
        return index >= 0 && _tokens[index].IsName && !IsSymbol(index - 1, ".") ? index : -1;
    }

    private ColumnReference? Column(int first)
    {
        if (_scopes[first] is not { } scope) return null;
        List<string> parts = Chain(first, out int next);
        // A call, "name.*", or a field of a composite value such as (name).field: the wrong name is not this column.
        if (IsSymbol(next, "(")) return null;
        int after = next;
        while (IsSymbol(after, ")")) after++;
        if (IsSymbol(after, ".")) return null;

        var found = new List<RelationName>();
        if (parts.Count == 1)
        {
            if (scope.UpdateTarget is { } target && first < scope.UpdateSetEnd && IsSymbol(next, "=")
                && (Is(first - 1, "set") || IsSymbol(first - 1, ",")))
                return new(parts[0], [target]);
            for (Scope? level = scope; level is not null; level = level.Parent)
                foreach (Source source in level.Sources)
                {
                    if (source.Relation is null) return null;
                    if (!found.Contains(source.Relation)) found.Add(source.Relation);
                }
            return found.Count == 0 ? null : new(parts[0], found);
        }
        if (parts.Count > 3) return null;
        string? schema = parts.Count == 3 ? parts[0] : null;
        string qualifier = parts[^2];
        for (Scope? level = scope; level is not null; level = level.Parent)
            foreach (Source source in level.Sources)
            {
                if (source.Name != qualifier) continue;
                if (schema is not null && (source.Aliased || (source.Relation?.Schema is { } named && named != schema))) continue;
                if (source.Relation is null) return null;
                if (!found.Contains(source.Relation)) found.Add(source.Relation);
            }
        // Two relations behind one name: which one PostgreSQL chose depends on visibility rules that are not modelled here.
        return found.Count == 1 ? new(parts[^1], found) : null;
    }

    // ---- Statement structure ----

    private void Statement()
    {
        int i = 0;
        if (Is(i, "explain"))
        {
            i++;
            if (IsSymbol(i, "(") && !StartsQuery(i + 1)) i = _close[i] + 1;
            while (Is(i, "analyze") || Is(i, "verbose")) i++;
        }
        Block(i, _tokens.Count, null, 0);
    }

    /// <summary>One complete statement or query between two token indexes, including its WITH list and set operations.</summary>
    private void Block(int i, int end, Scope? parent, int depth)
    {
        if (depth > MaxDepth) { _failed = true; return; }
        if (Is(i, "with")) i = WithList(i + 1, end, parent, depth);
        if (_failed) return;
        if (Is(i, "insert")) { Insert(i, end, parent, depth); return; }
        if (Is(i, "update")) { Update(i, end, parent, depth); return; }
        if (Is(i, "delete")) { Delete(i, end, parent, depth); return; }
        if (!StartsQuery(i) && !IsSymbol(i, "(")) { _failed = true; return; }

        int start = i;
        bool combined = false;
        for (int j = i; j < end && !_failed; j = Next(j))
        {
            if (!Is(j, "union") && !Is(j, "intersect") && !Is(j, "except")) continue;
            Arm(start, j, parent, depth);
            combined = true;
            if (Is(j + 1, "all") || Is(j + 1, "distinct")) j++;
            start = j + 1;
        }
        if (_failed) return;
        if (combined)
        {
            // ORDER BY after a set operation sees only output columns, not the last arm's tables: leave it without a scope.
            int order = Find(start, end, "order");
            if (order >= 0) end = order;
        }
        Arm(start, end, parent, depth);
    }

    private void Arm(int i, int end, Scope? parent, int depth)
    {
        var scope = new Scope(parent);
        if (Is(i, "table"))
        {
            Relation(Is(i + 1, "only") ? i + 2 : i + 1, scope);
            return;
        }
        int from = Is(i, "select") ? FindFrom(i, end) : -1;
        Walk(i, from < 0 ? end : from, scope, depth);
        if (from < 0 || _failed) return;
        int next = FromList(from + 1, end, scope, depth);
        Walk(next, end, scope, depth);
    }

    private int WithList(int i, int end, Scope? parent, int depth)
    {
        if (Is(i, "recursive")) i++;
        while (i < end)
        {
            if (!_tokens[i].IsName) break;
            _ctes.Add(_tokens[i].Text);
            i++;
            if (IsSymbol(i, "(")) i = _close[i] + 1;
            if (!IsWord(i, "as")) break;
            i++;
            if (IsWord(i, "not")) i++;
            if (IsWord(i, "materialized")) i++;
            if (!IsSymbol(i, "(")) break;
            Block(i + 1, _close[i], parent, depth + 1);
            if (_failed) return end;
            i = _close[i] + 1;
            if (!IsSymbol(i, ",")) return i;
            i++;
        }
        _failed = true;
        return end;
    }

    private void Insert(int i, int end, Scope? parent, int depth)
    {
        var scope = new Scope(parent);
        if (!Is(i + 1, "into")) { _failed = true; return; }
        RelationName? target = RelationAt(i + 2, out i);
        if (target is null) return;
        string? alias = null;
        if (IsWord(i, "as"))
        {
            alias = NameAt(i + 1);
            if (alias is null) return;
            i += 2;
        }
        scope.Sources.Add(new(alias ?? target.Name, alias is not null, target));
        if (IsSymbol(i, "(") && !StartsQuery(i + 1) && !IsSymbol(i + 1, "("))
        {
            Walk(i, _close[i] + 1, scope, depth);
            i = _close[i] + 1;
        }
        if (Is(i, "overriding")) i += 3;
        int tail = end;
        for (int j = i; j < end; j = Next(j))
        {
            bool conflict = Is(j, "on") && Is(j + 1, "conflict");
            if (!conflict && !Is(j, "returning")) continue;
            if (conflict) scope.Sources.Add(new("excluded", true, target));
            tail = j;
            break;
        }
        // The inserted query does not see the target table.
        if (!Is(i, "default")) Block(i, tail, parent, depth + 1);
        Walk(tail, end, scope, depth);
    }

    private void Update(int i, int end, Scope? parent, int depth)
    {
        var scope = new Scope(parent);
        i = Target(i + 1, scope);
        if (_failed) return;
        if (!Is(i, "set")) { _failed = true; return; }
        int from = FindFrom(i, end);
        int setEnd = from;
        if (setEnd < 0) setEnd = Find(i, end, "where");
        if (setEnd < 0) setEnd = Find(i, end, "returning");
        scope.UpdateTarget = scope.Sources[0].Relation;
        scope.UpdateSetEnd = setEnd < 0 ? end : setEnd;
        Walk(i, from < 0 ? end : from, scope, depth);
        if (from < 0 || _failed) return;
        Walk(FromList(from + 1, end, scope, depth), end, scope, depth);
    }

    private void Delete(int i, int end, Scope? parent, int depth)
    {
        var scope = new Scope(parent);
        if (!Is(i + 1, "from")) { _failed = true; return; }
        i = Target(i + 2, scope);
        if (_failed) return;
        if (Is(i, "using")) i = FromList(i + 1, end, scope, depth);
        Walk(i, end, scope, depth);
    }

    /// <summary>An UPDATE or DELETE target: [ONLY] name [*] [[AS] alias].</summary>
    private int Target(int i, Scope scope)
    {
        if (Is(i, "only")) i++;
        RelationName? target = RelationAt(i, out i);
        if (target is null) return i;
        if (IsSymbol(i, "*")) i++;
        string? alias = Alias(ref i);
        scope.Sources.Add(new(alias ?? target.Name, alias is not null, target));
        return i;
    }

    /// <summary>Reads a FROM or USING list and returns the index of the first token after it.</summary>
    private int FromList(int i, int end, Scope scope, int depth)
    {
        if (depth > MaxDepth) _failed = true;
        while (!_failed)
        {
            i = FromItem(i, scope, depth);
            while (!_failed)
            {
                if (i >= end) return end;
                if (IsSymbol(i, ",")) { i++; break; }
                int join = JoinEnd(i);
                if (join > 0) { i = join; break; }
                if (Is(i, "on"))
                {
                    int stop = i + 1;
                    while (stop < end && !IsSymbol(stop, ",") && JoinEnd(stop) == 0 && !Is(stop, "on") && !Is(stop, "using") && !EndsFrom(stop))
                        stop = Next(stop);
                    Walk(i, stop, scope, depth);
                    i = stop;
                }
                else if (Is(i, "using") && IsSymbol(i + 1, "("))
                {
                    Walk(i, _close[i + 1] + 1, scope, depth);
                    i = _close[i + 1] + 1;
                    if (IsWord(i, "as")) _failed = true;
                }
                else if (EndsFrom(i)) return i;
                else _failed = true;
            }
        }
        return end;
    }

    private int FromItem(int i, Scope scope, int depth)
    {
        bool lateral = Is(i, "lateral");
        if (lateral) i++;
        if (IsSymbol(i, "("))
        {
            int close = _close[i];
            if (StartsQuery(i + 1))
            {
                // A derived table does not see its siblings unless it is LATERAL.
                Block(i + 1, close, lateral ? scope : scope.Parent, depth + 1);
                i = close + 1;
                string? derived = Alias(ref i);
                SkipColumnAliases(ref i);
                scope.Sources.Add(new(derived, true, null));
                return i;
            }
            // A parenthesized join. "((" can start either form, so it is not read.
            if (IsSymbol(i + 1, "(") || FromList(i + 1, close, scope, depth + 1) != close) _failed = true;
            i = close + 1;
            if (Alias(ref i) is not null) _failed = true;
            return i;
        }
        if (Is(i, "rows") && Is(i + 1, "from") && IsSymbol(i + 2, "("))
            return FunctionItem(i + 2, null, scope, depth);
        if (Is(i, "only")) i++;
        return Relation(i, scope, depth);
    }

    private int Relation(int i, Scope scope, int depth = 0)
    {
        int first = i;
        List<string> parts = Chain(i, out i);
        if (parts.Count == 0) { _failed = true; return i; }
        if (IsSymbol(i, "(")) return FunctionItem(i, parts[^1], scope, depth);
        RelationName? relation = parts.Count switch
        {
            1 => new(null, parts[0]),
            2 => new(parts[0], parts[1]),
            _ => null
        };
        if (relation is { Schema: null } && _ctes.Contains(relation.Name)) relation = null;
        if (relation is not null) _relations[first] = relation;
        if (IsSymbol(i, "*")) i++;
        string? alias = Alias(ref i);
        if (SkipColumnAliases(ref i)) relation = null;
        if (Is(i, "tablesample"))
        {
            Chain(i + 1, out i);
            if (IsSymbol(i, "(")) i = _close[i] + 1;
            if (Is(i, "repeatable") && IsSymbol(i + 1, "(")) i = _close[i + 1] + 1;
        }
        scope.Sources.Add(new(alias ?? parts[^1], alias is not null, relation));
        return i;
    }

    private int FunctionItem(int open, string? name, Scope scope, int depth)
    {
        int i = _close[open] + 1;
        Walk(open, i, scope, depth);
        if (Is(i, "with") && Is(i + 1, "ordinality")) i += 2;
        string? alias = Alias(ref i);
        SkipColumnAliases(ref i);
        scope.Sources.Add(new(alias ?? name, true, null));
        return i;
    }

    /// <summary>Assigns the scope to expression tokens and descends into the subqueries between them.</summary>
    private void Walk(int i, int end, Scope scope, int depth)
    {
        if (depth > MaxDepth) _failed = true;
        while (i < end && !_failed)
        {
            _scopes[i] = scope;
            if (IsOpen(i))
            {
                if (IsSymbol(i, "(") && StartsQuery(i + 1)) Block(i + 1, _close[i], scope, depth + 1);
                else Walk(i + 1, _close[i], scope, depth + 1);
            }
            i = Next(i);
        }
    }

    // ---- Token helpers ----

    private RelationName? RelationAt(int i, out int next)
    {
        List<string> parts = Chain(i, out next);
        if (parts.Count is not (1 or 2)) { _failed = true; return null; }
        RelationName relation = parts.Count == 1 ? new(null, parts[0]) : new(parts[0], parts[1]);
        _relations[i] = relation;
        return relation;
    }

    private string? NameAt(int i)
    {
        if (i < _tokens.Count && _tokens[i].IsName) return _tokens[i].Text;
        _failed = true;
        return null;
    }

    private List<string> Chain(int i, out int next)
    {
        var parts = new List<string>(3);
        while (i < _tokens.Count && _tokens[i].IsName)
        {
            parts.Add(_tokens[i++].Text);
            if (!IsSymbol(i, ".") || i + 1 >= _tokens.Count || !_tokens[i + 1].IsName) break;
            i++;
        }
        next = i;
        return parts;
    }

    private string? Alias(ref int i)
    {
        if (IsWord(i, "as"))
        {
            i++;
            // "AS (name type, ...)" describes a record function's columns and has no alias.
            return IsSymbol(i, "(") ? null : NameAt(i++);
        }
        if (i >= _tokens.Count || !_tokens[i].IsName || (_tokens[i].Kind == Kind.Word && FollowsFromItem(_tokens[i].Text))) return null;
        return _tokens[i++].Text;
    }

    private bool SkipColumnAliases(ref int i)
    {
        if (!IsSymbol(i, "(")) return false;
        i = _close[i] + 1;
        return true;
    }

    // Keywords that can follow a FROM item or DML target; PostgreSQL does not accept them as an alias without AS there.
    private static bool FollowsFromItem(string word) => word is "on" or "using" or "join" or "inner" or "cross" or "natural" or "left" or "right" or "full"
        or "tablesample" or "set" or "with" || EndsFrom(word);

    private static bool EndsFrom(string word) => word is "where" or "group" or "having" or "window" or "order" or "limit" or "offset" or "fetch" or "for" or "returning";

    private bool EndsFrom(int i) => i < _tokens.Count && _tokens[i].Kind == Kind.Word && !IsLabel(i) && EndsFrom(_tokens[i].Text);

    /// <summary>Index after a JOIN operator starting at <paramref name="i"/>, or 0. left(...) and similar calls are not joins.</summary>
    private int JoinEnd(int i)
    {
        while (Is(i, "natural") || Is(i, "inner") || Is(i, "cross") || Is(i, "left") || Is(i, "right") || Is(i, "full") || Is(i, "outer")) i++;
        return Is(i, "join") ? i + 1 : 0;
    }

    private bool StartsQuery(int i) => Is(i, "select") || Is(i, "with") || Is(i, "table") || (Is(i, "values") && IsSymbol(i + 1, "("));

    private int FindFrom(int i, int end)
    {
        // IS DISTINCT FROM is an operator.
        int from = Find(i, end, "from");
        while (from >= 0 && Is(from - 1, "distinct")) from = Find(from + 1, end, "from");
        return from;
    }

    private int Find(int i, int end, string word)
    {
        for (; i < end; i = Next(i))
            if (Is(i, word)) return i;
        return -1;
    }

    private int Next(int i) => IsOpen(i) ? _close[i] + 1 : i + 1;
    private bool IsOpen(int i) => IsSymbol(i, "(") || IsSymbol(i, "[");
    private bool IsSymbol(int i, string symbol) => i >= 0 && i < _tokens.Count && _tokens[i].Kind == Kind.Symbol && _tokens[i].Text == symbol;
    private bool IsWord(int i, string word) => i >= 0 && i < _tokens.Count && _tokens[i].Kind == Kind.Word && _tokens[i].Text == word;

    /// <summary>An unquoted word used as a keyword: not a field name after "." and not a label after AS.</summary>
    private bool Is(int i, string word) => IsWord(i, word) && !IsLabel(i);
    private bool IsLabel(int i) => IsSymbol(i - 1, ".") || Is(i - 1, "as");

    // ---- Lexer (PostgreSQL rules with standard_conforming_strings=on, which every session sets) ----

    private bool MatchBrackets()
    {
        _close = new int[_tokens.Count];
        var open = new Stack<int>();
        for (int i = 0; i < _tokens.Count; i++)
        {
            if (IsOpen(i)) { open.Push(i); continue; }
            bool round = IsSymbol(i, ")");
            if (!round && !IsSymbol(i, "]")) continue;
            if (!open.TryPop(out int start) || IsSymbol(start, "(") != round) return false;
            _close[start] = i;
        }
        return open.Count == 0;
    }

    private bool Tokenize(string sql)
    {
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            char following = i + 1 < sql.Length ? sql[i + 1] : '\0';
            int start = i;
            if (c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v') { i++; continue; }
            if (c == '-' && following == '-')
            {
                while (i < sql.Length && sql[i] is not ('\n' or '\r')) i++;
                continue;
            }
            if (c == '/' && following == '*')
            {
                i = CommentEnd(sql, i);
                if (i < 0) return false;
                continue;
            }
            if (c is '\'' or '"')
            {
                i = QuotedEnd(sql, i, false);
                if (i < 0) return false;
                if (c == '\'') { _tokens.Add(new(Kind.Other, start, "")); continue; }
                if (!AddName(Kind.Quoted, start, sql[(start + 1)..(i - 1)].Replace("\"\"", "\"", StringComparison.Ordinal))) return false;
                continue;
            }
            if (c == '$')
            {
                i++;
                if (char.IsAsciiDigit(following)) { while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++; }
                else
                {
                    while (i < sql.Length && IsNamePart(sql[i]) && sql[i] != '$') i++;
                    if (i >= sql.Length || sql[i] != '$') return false;
                    string tag = sql[start..(i + 1)];
                    int close = sql.IndexOf(tag, i + 1, StringComparison.Ordinal);
                    if (close < 0) return false;
                    i = close + tag.Length;
                }
                _tokens.Add(new(Kind.Other, start, ""));
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(following)))
            {
                while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] is '.' or '_')) i++;
                if (i < sql.Length && sql[i] is 'e' or 'E')
                {
                    i++;
                    if (i < sql.Length && sql[i] is '+' or '-') i++;
                    if (i >= sql.Length || !char.IsAsciiDigit(sql[i])) return false;
                    while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] == '_')) i++;
                }
                // Old servers read "1from" as two tokens and new ones reject it; hexadecimal literals are not worth a rule either.
                if (i < sql.Length && IsNameStart(sql[i])) return false;
                _tokens.Add(new(Kind.Other, start, ""));
                continue;
            }
            if (IsNameStart(c))
            {
                while (i < sql.Length && IsNamePart(sql[i])) i++;
                string word = string.Create(i - start, (sql, start), static (span, state) =>
                {
                    // PostgreSQL folds only ASCII letters in multibyte encodings.
                    for (int j = 0; j < span.Length; j++)
                    {
                        char letter = state.sql[state.start + j];
                        span[j] = char.IsAsciiLetterUpper(letter) ? (char)(letter | 0x20) : letter;
                    }
                });
                char next = i < sql.Length ? sql[i] : '\0';
                if (next == '&' && word == "u" && i + 1 < sql.Length && sql[i + 1] is '\'' or '"') return false;
                if (next == '\'' && word is "e" or "b" or "x" or "n")
                {
                    i = QuotedEnd(sql, i, word == "e");
                    if (i < 0) return false;
                    _tokens.Add(new(Kind.Other, start, ""));
                    continue;
                }
                if (!AddName(Kind.Word, start, word)) return false;
                continue;
            }
            _tokens.Add(new(Kind.Symbol, start, c.ToString()));
            i++;
        }
        return true;
    }

    // PostgreSQL truncates longer identifiers; such a name is not worth resolving.
    private bool AddName(Kind kind, int start, string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxIdentifierBytes) return false;
        _tokens.Add(new(kind, start, text));
        return true;
    }

    private static int CommentEnd(string sql, int i)
    {
        int depth = 0;
        while (i + 1 < sql.Length)
        {
            if (sql[i] == '/' && sql[i + 1] == '*') { depth++; i += 2; }
            else if (sql[i] == '*' && sql[i + 1] == '/')
            {
                i += 2;
                if (--depth == 0) return i;
            }
            else i++;
        }
        return -1;
    }

    private static int QuotedEnd(string sql, int i, bool escapes)
    {
        char quote = sql[i++];
        while (i < sql.Length)
        {
            if (escapes && sql[i] == '\\') { i += 2; continue; }
            if (sql[i++] != quote) continue;
            if (i >= sql.Length || sql[i] != quote) return i;
            i++;
        }
        return -1;
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c >= 0x80;
    private static bool IsNamePart(char c) => IsNameStart(c) || char.IsAsciiDigit(c) || c == '$';
}
