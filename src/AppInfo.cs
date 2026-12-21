using System.Reflection;

namespace AleVista;

internal static class AppInfo
{
    /// <summary>Versionsnummer, z. B. „1.0.13“ (wird beim Bauen auf GitHub gesetzt: 1.0.&lt;Lauf-Nummer&gt;).</summary>
    public static string Version { get; } = ReadVersion();

    static string ReadVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? "?" : $"{v.Major}.{v.Minor}.{v.Build}";
    }
}
