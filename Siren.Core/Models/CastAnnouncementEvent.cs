namespace Siren.Core.Models;

public sealed record CastAnnouncementEvent(
    CastSnapshot Snapshot,
    string FormattedText,
    DateTimeOffset TimestampUtc,
    bool WasMuted,
    string? MuteReason);
