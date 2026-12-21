using Claudive.Core.Brain;

namespace Claudive.App;

/// <summary>
/// What the Brain page needs to show and change the Claude account: the state as last checked,
/// and sign in and sign out. Kept apart from the window, so the self-test can show each state.
/// </summary>
public sealed class ClaudeAccountLink
{
    public required Func<ClaudeCli.AuthStatus?> Current { get; init; }
    /// <summary>Opens the sign-in. Claudive connects by itself once it is done.</summary>
    public required Action SignIn { get; init; }
    public required Func<Task> SignOut { get; init; }
    /// <summary>True while Claudive waits for a sign-in to finish in the browser.</summary>
    public Func<bool> Waiting { get; init; } = () => false;

    /// <summary>Raised (on any thread) when the account or the waiting state changed.</summary>
    public event Action? Changed;
    public void RaiseChanged() => Changed?.Invoke();
}
