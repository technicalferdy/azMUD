using AzMud.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AzMud.App.ViewModels;

/// <summary>
/// Fast Walk (the toolbar's runner, Ctrl+S, Actions › Speedwalk to Path): walks one of the session's paths (#PATH), the
/// shipped directions or directions typed in its window, forwards or back the other way. The window stays open and in
/// front while the game is played.
/// </summary>
public sealed partial class SessionViewModel
{
    /// <summary>The toolbar's Fast Walk button is lit: its window is open.</summary>
    [ObservableProperty]
    public partial bool IsFastWalkOpen { get; set; }

    /// <summary>Ctrl+S and the menu: opens the window, or goes to it when it is open behind the keyboard.</summary>
    public Task SpeedwalkToPath()
    {
        ShowFastWalk(toggle: false);
        return Task.CompletedTask;
    }

    /// <summary>The toolbar's button: opens the window, or closes it.</summary>
    public void ToggleFastWalk() => ShowFastWalk(toggle: true);

    /// <summary>Closes the open window (made with it: the tab's session may be gone by then).</summary>
    private Action? _closeFastWalk;

    private void ShowFastWalk(bool toggle)
    {
        if (_session is not { Profile: { } profile } session) return;
        bool Show(bool close) => Shell.Windows.ShowFastWalk((nameof(ShowFastWalk), this), $"Fast Walk: {profile.Name}",
            () => FastWalkDirections.Paths(profile),
            path => AzMud.ZScript.Runtime.DirectionTable.For(profile).Reverse(path),
            directions =>
            {
                if (FastWalkDirections.Command(profile, directions) is { } command) session.SubmitInput(command);
            },
            closed: () => IsFastWalkOpen = false, toggle: close);
        IsFastWalkOpen = Show(toggle);
        _closeFastWalk = () => Show(true);
    }

    /// <summary>The session goes: so does its window.</summary>
    private void CloseFastWalk()
    {
        if (IsFastWalkOpen) _closeFastWalk?.Invoke();
        _closeFastWalk = null;
    }
}
