namespace Siren.Core.Models;

[Flags]
public enum WatchSourceFlags
{
    None = 0,
    Target = 1 << 0,
    FocusTarget = 1 << 1,
    TargetOfTarget = 1 << 2,
    Boss = 1 << 3,
}
