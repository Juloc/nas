using Base.Core;
using Base.Ui;

namespace Nas;

/// <summary>What the pages of the plan share: how a refused post is shown again, and a time field's value.</summary>
internal static class PlanPageParts
{
    /// <summary>A refusal with wrong fields shows the form again with each field marked; any other refusal is shown at the top of the form (FORM-02).</summary>
    public static PageResult Again(Error e) => e.Fields is { Count: > 0 } ? PageResult.ShowAgain(e) : PageResult.Again(e);

    public static string Span(int from, int to) => NasInput.FormatTime(from) + " – " + NasInput.FormatTime(to);
}
