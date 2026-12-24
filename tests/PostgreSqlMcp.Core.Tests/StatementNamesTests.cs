// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Core.Tests;

/// <summary>
/// Which relations a wrong name can belong to. "^" marks the error position PostgreSQL reports. An expected null means the
/// statement does not settle it, and naming a relation there would be a guess.
/// </summary>
public sealed class StatementNamesTests
{
    [Theory]
    // The owner's repeated failure, and the same reference by table name, schema and quoting.
    [InlineData("select ^f.id from feature f", "id", "\"feature\"")]
    [InlineData("SELECT ^F.Id FROM Feature AS f", "id", "\"feature\"")]
    [InlineData("select ^feature.id from feature", "id", "\"feature\"")]
    [InlineData("select ^app.feature.id from app.feature", "id", "\"app\".\"feature\"")]
    [InlineData("select ^\"F\".\"Id\" from \"My \"\"T\" \"F\"", "Id", "\"My \"\"T\"")]
    // Positions count code points, and comments, strings and dollar quotes hide their content.
    [InlineData("select '\U0001F600 from x f', $a$ from y f $a$, E'\\' from z f' /* from w /* f */ */, ^f.id -- from v f\n from feature f", "id", "\"feature\"")]
    // A name without a qualifier can belong to every table in scope.
    [InlineData("select ^id from feature", "id", "\"feature\"")]
    [InlineData("select ^id from feature f join task t on t.feature_id = f.feature_id", "id", "\"feature\"|\"task\"")]
    [InlineData("select 1 from feature f left join task t using (feature_id), only note n where ^id = 1", "id", "\"feature\"|\"task\"|\"note\"")]
    [InlineData("select ^id from (feature f cross join task t)", "id", "\"feature\"|\"task\"")]
    [InlineData("select ^id from feature a join feature b on left(a.x, 1) is distinct from right(b.x, 1)", "id", "\"feature\"")]
    // Aliases are resolved in the query that uses them.
    [InlineData("select x.a from task x union all select ^x.id from feature x", "id", "\"feature\"")]
    [InlineData("select 1 from task t where exists (select 1 from feature f where ^t.id = f.feature_id)", "id", "\"task\"")]
    [InlineData("select 1 from task t where exists (select 1 from feature f where ^id = 1)", "id", "\"feature\"|\"task\"")]
    [InlineData("select 1 from (select ^id from feature) s", "id", "\"feature\"")]
    [InlineData("with c as (select ^f.id from feature f) select * from c", "id", "\"feature\"")]
    [InlineData("with c as (select 1) select ^f.id from feature f join c on true", "id", "\"feature\"")]
    [InlineData("select 1 from task t, lateral (select ^t.id) s", "id", "\"task\"")]
    [InlineData("select extract(year from ^f.id) from feature f where a is not distinct from b order by substring(c from 2)", "id", "\"feature\"")]
    [InlineData("select a as \"from\", b as from, ^f.id from feature f", "id", "\"feature\"")]
    [InlineData("explain (costs off) select ^f.id from feature f", "id", "\"feature\"")]
    // Data changes.
    [InlineData("update feature set title = 'x', ^nme = 'y' from (select 1) s where true", "nme", "\"feature\"")]
    [InlineData("update feature f set title = ^t.id from task t", "id", "\"task\"")]
    [InlineData("insert into feature (title, ^nme) select title, 1 from task", "nme", "\"feature\"")]
    [InlineData("insert into feature (title) select ^t.id from task t on conflict (title) do nothing", "id", "\"task\"")]
    [InlineData("insert into feature as f (title) values (1) on conflict (title) do update set title = ^excluded.nme", "nme", "\"feature\"")]
    [InlineData("delete from feature f using task t where ^t.id = 1 returning f.title", "id", "\"task\"")]
    public void A_wrong_column_is_traced_to_its_relations(string marked, string column, string relations)
    {
        (string sql, int position) = Unmark(marked);

        ColumnReference? found = StatementNames.FindColumn(sql, position);

        Assert.NotNull(found);
        Assert.Equal(column, found.Column);
        Assert.Equal(relations, string.Join('|', found.Relations.Select(static relation => relation.Quoted)));
    }

    [Theory]
    // The alias is a CTE, a subquery, a function or a table with renamed columns.
    [InlineData("with c as (select feature_id from feature) select ^c.id from c")]
    [InlineData("with feature as (select 1 as x) select ^feature.id from feature")]
    [InlineData("with recursive c(x) as (select 1 union all select ^c.id from c) select 1 from c")]
    [InlineData("select ^s.id from (select feature_id from feature) s")]
    [InlineData("select ^g.id from generate_series(1, 2) g, feature f")]
    [InlineData("select ^g.id from rows from (generate_series(1, 2)) with ordinality g, feature f")]
    [InlineData("select ^f.id from feature f(a, b)")]
    // A subquery beside the table can also be the owner of a name without a qualifier.
    [InlineData("select ^id from feature f join (select 1 as x) s on true")]
    [InlineData("select ^id from (select feature_id from feature) s")]
    // One alias, two visible tables.
    [InlineData("select 1 from feature f where exists (select 1 from task f where ^f.id = 1)")]
    // ORDER BY after a set operation sees output columns only.
    [InlineData("select title from feature union select title from task order by ^id")]
    // Fields of composite values, calls and references that are not columns.
    [InlineData("select (^f.owner).id from feature f")]
    [InlineData("select ^f.id(1) from feature f")]
    [InlineData("insert into feature values (^abc)")]
    // Not read at all.
    [InlineData("merge into feature f using task t on true when matched then update set title = ^t.id")]
    [InlineData("create table x as select ^f.id from feature f")]
    [InlineData("select ^f.id from ((feature f cross join task t) cross join note n)")]
    [InlineData("select U&'x', ^f.id from feature f")]
    public void An_unsettled_wrong_column_names_no_relation(string marked)
    {
        (string sql, int position) = Unmark(marked);

        Assert.Null(StatementNames.FindColumn(sql, position));
    }

    [Theory]
    [InlineData("select * from ^featur", "\"featur\"")]
    [InlineData("select * from feature f join ^App.Tsk t on true", "\"app\".\"tsk\"")]
    [InlineData("select (select count(*) from ^featur)", "\"featur\"")]
    [InlineData("insert into ^featur (a) values (1)", "\"featur\"")]
    [InlineData("update ^featur set a = 1", "\"featur\"")]
    [InlineData("delete from ^featur", "\"featur\"")]
    [InlineData("table ^featur", "\"featur\"")]
    // "missing FROM-clause entry" has the same SQLSTATE, but its position is a qualifier, not a relation.
    [InlineData("select ^x.id from feature f", null)]
    [InlineData("select * from ^featur(1)", null)]
    public void A_wrong_relation_is_read_only_where_a_relation_is_named(string marked, string? relation)
    {
        (string sql, int position) = Unmark(marked);

        Assert.Equal(relation, StatementNames.FindRelation(sql, position)?.Quoted);
    }

    [Fact]
    public void Nesting_beyond_the_limit_is_not_followed()
    {
        string sql = "select f.id, " + new string('(', 60000) + "1" + new string(')', 60000) + " from feature f";

        Assert.Null(StatementNames.FindColumn(sql, 8));
    }

    [Fact]
    public void Any_prefix_and_position_is_handled_without_an_exception()
    {
        const string sql = "with c(a) as materialized (select 1) insert into s.t as x (a, b) select e'\\'', \"q\", f.id[1] from only a.b * as f "
            + "left join lateral (select 1) g using (k), rows from (h(1)) with ordinality where $1 = $x$ $x$ on conflict do update set a = 1e5 returning *";
        for (int length = 0; length <= sql.Length; length++)
            for (int position = 0; position <= length + 1; position += 7)
            {
                StatementNames.FindColumn(sql[..length], position);
                StatementNames.FindRelation(sql[..length], position);
            }
    }

    private static (string Sql, int Position) Unmark(string marked)
    {
        int index = marked.IndexOf('^', StringComparison.Ordinal);
        return (marked.Remove(index, 1), marked[..index].EnumerateRunes().Count() + 1);
    }
}
