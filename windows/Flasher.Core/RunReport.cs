using System.Text;

namespace JeepFlasher.Core;

/// <summary>
/// Collects titled sections over one flashing session and writes them as ONE text file.
/// <para>
/// CRITICAL: the report must NEVER contain the cable's serial number or the PC/computer name. There is deliberately no
/// field for either. The text passed in is written as is, so callers must not put either one into a title, line, key or
/// value, including by way of an error message, a driver string or a file path.
/// </para>
/// </summary>
public sealed class RunReport
{
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly StringBuilder _body = new();

    /// <summary>Starts a new titled section.</summary>
    public void Section(string title) => Append("\r\n## " + title);

    /// <summary>Adds a line of text to the current section.</summary>
    public void Line(string text) => Append(text);

    /// <summary>Adds a "key: value" line to the current section.</summary>
    public void Result(string key, string value) => Append(key + ": " + value);

    /// <summary>The whole report: header, UTC time the session started, then everything in the order added.</summary>
    public string Build() =>
        "# JeepFlasher session report\r\n"
        + "UTC: " + _started.ToString("yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "\r\n"
        + _body;

    /// <summary>Writes <see cref="Build"/> to <paramref name="path"/> (UTF-8), replacing any file there.</summary>
    public void Save(string path) => File.WriteAllText(path, Build(), new UTF8Encoding(false));

    private void Append(string line) => _body.Append(line).Append("\r\n");
}
