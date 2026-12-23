using System.Reflection;
using System.Runtime.CompilerServices;
using Base.Service;
using Nas.Backup;
using Nas.Plan;

namespace Nas.Tests;

/// <summary>The labels of the NAS tools (plan "MCP", TOOL-03, TOOL-04): pure checks over the service classes, no database.</summary>
public class ToolLabelTests
{
    private static readonly Assembly App = typeof(NasStore).Assembly;

    /// <summary>The Info of a service without building it: Info of these services names no dependency.</summary>
    private static ServiceInfo InfoOf(Type t) => ((IService)RuntimeHelpers.GetUninitializedObject(t)).Info;

    private static IEnumerable<Type> ToolTypes() => App.GetTypes().Where(t => !t.IsAbstract && typeof(IService).IsAssignableFrom(t) && ToolMarks.IsTool(t));

    public static TheoryData<string, Danger> Table => new()
    {
        { "nas_status", Danger.None }, { "nas_wake", Danger.Routine }, { "nas_release", Danger.Routine },
        { "nas_read_history", Danger.None }, { "nas_read_plan", Danger.None }, { "nas_read_access", Danger.None }, { "nas_read_settings", Danger.None }, { "nas_read_backup_target", Danger.None },
        { "nas_save_window", Danger.Routine }, { "nas_save_care", Danger.Routine }, { "nas_stay_awake", Danger.Routine }, { "nas_skip_evening", Danger.Routine },
        { "nas_end_lease", Danger.Routine }, { "nas_check_connection", Danger.Routine }, { "nas_set_wol_target", Danger.Routine },
        { "nas_delete_window", Danger.Dangerous }, { "nas_delete_rule", Danger.Dangerous }, { "nas_save_rule", Danger.Dangerous }, { "nas_set_automatics", Danger.Dangerous }, { "nas_save_place", Danger.Dangerous },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Every_tool_has_the_danger_of_the_plan_and_a_read_changes_nothing(string tool, Danger danger)
    {
        var type = ToolTypes().SingleOrDefault(t => ToolMarks.Name(t) == tool);
        Assert.NotNull(type);
        var info = InfoOf(type!);
        Assert.Equal(danger, info.Danger);
        Assert.Equal(danger == Danger.None, info.Op == Op.Read);
        Assert.Equal(tool is "nas_status" or "nas_wake" or "nas_release" ? Area.User : Area.Admin, info.Area);          // the first three are for everyone who may wake the NAS
        if (danger == Danger.Dangerous) Assert.Null(info.Undo);
    }

    [Fact]
    public void The_table_names_every_tool_of_the_app_and_no_other()
    {
        var named = Table.Select(r => (string)((ITheoryDataRow)r).GetData()[0]!).ToHashSet();
        Assert.Equal(named.OrderBy(x => x), ToolTypes().Select(ToolMarks.Name).OrderBy(x => x));
    }

    [Fact]
    public void A_window_the_ai_deletes_is_put_back_as_it_was()
    {
        Assert.Equal(typeof(RestoreNasWindow), InfoOf(typeof(NasDeleteWindow)).Restore);
        var row = new WindowRow(Guid.NewGuid(), 0b1010001, 18 * 60, 30, "Abend");
        Assert.Equal(new NasInput.Window(row.Label, row.Days, row.FromMin, row.ToMin), AiRecords.WindowFrom(AiRecords.Window(row).ToJsonString()));
        Assert.Null(AiRecords.WindowFrom("{}"));
        Assert.Null(AiRecords.WindowFrom("[1]"));
    }

    [Fact]
    public void A_rule_the_ai_deletes_is_put_back_as_it_was()
    {
        Assert.Equal(typeof(RestoreNasRule), InfoOf(typeof(NasDeleteRule)).Restore);
        var row = new RuleRow("files", "auto", 60, 7 * 60, 23 * 60, 10, 15);
        Assert.Equal(new NasInput.Rule(row.App, row.Kind, row.EveryMinutes, row.HoursFrom, row.HoursTo, row.LeaseMinutes, row.LeaseMax), AiRecords.RuleFrom(row.App, AiRecords.Rule(row).ToJsonString()));
        Assert.Null(AiRecords.RuleFrom("files", "{}"));
        Assert.Null(AiRecords.RuleFrom("files", "[1]"));
    }

    [Fact]
    public void Every_tool_that_may_look_as_if_it_went_out_says_whether_it_does_and_words_of_other_apps_are_marked()
    {
        Assert.Empty(ToolMarks.UnsaidOut(ToolTypes().Select(t => (IService)RuntimeHelpers.GetUninitializedObject(t))));
        Assert.True(InfoOf(typeof(NasReadHistory)).ForeignText);
        Assert.True(InfoOf(typeof(NasReadAccess)).ForeignText);
        Assert.True(InfoOf(typeof(NasSavePlace)).GoesOut);          // the stored password goes to the address it is given
        Assert.False(InfoOf(typeof(NasDeleteRule)).GoesOut);
        Assert.False(InfoOf(typeof(NasSetWolTarget)).GoesOut);
    }

    [Fact]
    public void No_tool_answer_or_input_has_a_password_field()
    {
        foreach (var t in ToolTypes())
        {
            var (tin, tout) = ToolMarks.Types(t);
            foreach (var root in new[] { tin, tout })
                foreach (var p in Members(root, []))
                {
                    var n = p.Name.ToLowerInvariant();
                    var bad = n.Contains("password") || n.Contains("secret") || n.Contains("passphrase") || n.Contains("token");
                    Assert.False(bad && p.Name != "HasPassword", $"{t.Name}: {p.DeclaringType!.Name}.{p.Name} looks like a secret");
                }
        }
    }

    [Fact]
    public void The_password_and_the_backup_target_make_are_no_tools()
    {
        Assert.False(ToolMarks.IsTool(typeof(SaveNasAccess)));
        Assert.False(ToolMarks.IsTool(typeof(DoorMakeBackupTarget)));
        Assert.DoesNotContain(ToolTypes(), t => t.Name.Contains("Access", StringComparison.Ordinal) && InfoOf(t).Op != Op.Read && ToolMarks.Name(t) != "nas_read_access");
        Assert.DoesNotContain(ToolTypes(), t => ToolMarks.Name(t) is "nas_save_access" or "nas_make_backup_target" or "nas_rotate_backup_target" or "nas_remove_backup_target");
        // the one backup tool reads, and its answer is not the door's (which has a password field)
        Assert.Equal(typeof(NasBackupTargetAnswer), ToolMarks.Types(typeof(NasReadBackupTarget)).Out);
    }

    private static IEnumerable<PropertyInfo> Members(Type t, HashSet<Type> seen)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t.IsGenericType) { foreach (var a in t.GetGenericArguments()) foreach (var m in Members(a, seen)) yield return m; }
        if (t.IsArray) foreach (var m in Members(t.GetElementType()!, seen)) yield return m;
        if (t.IsPrimitive || t == typeof(string) || t.Namespace?.StartsWith("System", StringComparison.Ordinal) == true && !t.IsGenericType || !seen.Add(t)) yield break;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            yield return p;
            foreach (var m in Members(p.PropertyType, seen)) yield return m;
        }
    }
}
