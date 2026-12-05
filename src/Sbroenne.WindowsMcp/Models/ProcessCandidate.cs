using System.Text.Json.Serialization;

namespace Sbroenne.WindowsMcp.Models;

/// <summary>A process offered for selection when a name matches several running processes.</summary>
/// <param name="Pid">The process id.</param>
/// <param name="Name">The process name without the .exe extension.</param>
/// <param name="StartTime">The UTC start time, or null when unavailable.</param>
/// <param name="MainWindowTitle">The main window title, empty when no title is reported, or null when unavailable.</param>
public sealed record ProcessCandidate(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("startTime"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? StartTime,
    [property: JsonPropertyName("mainWindowTitle"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? MainWindowTitle);
