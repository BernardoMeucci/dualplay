namespace DualPlay.Core.Contracts;

public sealed record PrerequisiteItem(
    string Id,
    string DisplayName,
    bool IsInstalled,
    bool IsRequired,
    bool RequiresRebootOnInstall,
    string? Version,
    string Details,
    string? WingetPackageId);

public sealed record PrerequisiteReport(
    DateTimeOffset CheckedAtUtc,
    bool AllRequiredInstalled,
    bool RebootRecommended,
    IReadOnlyList<PrerequisiteItem> Items);
