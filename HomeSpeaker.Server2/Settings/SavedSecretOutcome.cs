namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// The changes to save after <see cref="SavedSecretPolicy.Apply"/>: saved secrets it cleared (with <see cref="Notes"/>
/// saying so) and address changes it refused (<see cref="Errors"/>, by key, left out of <see cref="Changes"/>).
/// </summary>
public sealed record SavedSecretOutcome(
    IReadOnlyDictionary<string, string?> Changes,
    IReadOnlyList<string> Notes,
    IReadOnlyDictionary<string, string> Errors);
