namespace RbgCanInsight.Analysis.Projects;

/// <summary>Builds the main window title: product name, optional project name and a trailing asterisk for unsaved changes.</summary>
public static class WindowTitleFormatter
{
    public const string ProductTitle = "RBG CAN Insight — Offline CAN Trace Analysis Studio";

    public static string Format(string? projectName, bool isDirty)
    {
        var name = string.IsNullOrWhiteSpace(projectName) ? null : projectName.Trim();
        var title = name is null ? ProductTitle : name + " — " + ProductTitle;
        return isDirty ? title + " *" : title;
    }
}
