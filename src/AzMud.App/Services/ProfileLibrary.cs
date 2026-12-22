using System.Collections.ObjectModel;
using AzMud.App.Session;
using AzMud.Client.Threading;
using AzMud.Core.Model;

namespace AzMud.App.Services;

/// <summary>
/// The single in-memory set of profiles shared by the sessions dialog, running sessions and the settings editor,
/// so they all edit the same <see cref="Profile"/> instances. Persists through <see cref="IProfileStore"/>.
/// </summary>
/// <remarks>
/// <para><b>Background saving.</b> Scripts change profiles all the time (variables, <c>#ALIAS</c>/<c>#TRIGGER</c> at
/// run time, the mapper's location marker). <see cref="MarkDirty"/> records such a change; the profile is saved
/// <see cref="AutoSaveDelay"/> after the last change, and at most <see cref="AutoSaveMaxDelay"/> after the first unsaved
/// one while changes keep coming, so a crash loses a few seconds at most. The snapshot (serialized JSON) is taken on the
/// thread that owns the profiles (<see cref="Dispatcher"/>, the UI thread); the file is written on a worker thread, one
/// write at a time in order, atomically (temp file + rename). <see cref="Flush"/> (quit) saves what is left and waits.
/// Transient settings (loaded packages) are never written, and passwords stay in the credential store.</para>
/// <para><see cref="Save"/> saves at once and returns when the file is written.</para>
/// </remarks>
public sealed class ProfileLibrary : IDisposable
{
    private readonly IProfileStore _store;
    private readonly TimeProvider _time;
    private readonly IScriptDispatcher _dispatcher;
    private readonly object _gate = new();
    private readonly HashSet<Profile> _dirty = new(ReferenceEqualityComparer.Instance);
    private DateTimeOffset? _firstDirty;
    private ITimer? _timer;
    private Task _writes = Task.CompletedTask;
    private bool _disposed;

    public ProfileLibrary(IProfileStore store, TimeProvider? time = null, IScriptDispatcher? dispatcher = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _dispatcher = dispatcher ?? AvaloniaScriptDispatcher.Shared;
        // The Demo World (a fake built-in MUD) is no longer offered: a saved copy from an earlier version is left out of
        // the list (azMUD --demo still opens it).
        Profiles = new ObservableCollection<Profile>(store.LoadAll().Where(p => !SampleProfiles.IsDemo(p)));
    }

    public ObservableCollection<Profile> Profiles { get; }

    /// <summary>Where the profiles are saved (a <see cref="CredentialProfileStore"/> keeps passwords out of the files).</summary>
    public IProfileStore Store => _store;

    /// <summary>The credential store saved passwords go to, or null when profiles are saved without one.</summary>
    public ICredentialStore? Credentials => (_store as CredentialProfileStore)?.Credentials;

    /// <summary>Reads the profile's saved password now if it has not been read yet (see <see cref="CredentialProfileStore.EnsurePassword"/>).</summary>
    public string? EnsurePassword(Profile profile) =>
        _store is CredentialProfileStore store ? store.EnsurePassword(profile) : profile.Password;

    /// <summary>The profile's saved password could not be read (the Keychain's prompt was denied; see <see cref="CredentialProfileStore.IsPasswordUnreadable"/>).</summary>
    public bool IsPasswordUnreadable(Profile profile) => _store is CredentialProfileStore store && store.IsPasswordUnreadable(profile);

    /// <summary>How long after the last change a changed profile is saved.</summary>
    public TimeSpan AutoSaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest a change waits to be saved while changes keep coming.</summary>
    public TimeSpan AutoSaveMaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The thread profiles are snapshotted on (the UI thread in the app).</summary>
    public IScriptDispatcher Dispatcher => _dispatcher;

    /// <summary>Profile writes since the library was created (tests, diagnostics).</summary>
    public int WriteCount => Volatile.Read(ref _writeCount);

    private int _writeCount;

    /// <summary>Completes when every write queued so far has finished.</summary>
    public Task WhenWritten
    {
        get { lock (_gate) return _writes; }
    }

    public Profile Add(Profile profile)
    {
        Profiles.Add(profile);
        Save(profile);
        return profile;
    }

    /// <summary>Saves <paramref name="profile"/> now (it is no longer dirty) and waits until it is written.</summary>
    public void Save(Profile profile)
    {
        lock (_gate)
        {
            _dirty.Remove(profile);
            if (_dirty.Count == 0) StopTimer();
        }
        try { Queue(_store.PrepareSave(profile), profile.Name).Wait(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not save profile '{profile.Name}': {ex.Message}");
        }
    }

    /// <summary>
    /// A setting of <paramref name="profile"/> changed (a script, the mapper): save it soon, in the background (see the
    /// remarks). Profiles not in the library are ignored. Safe from any thread.
    /// </summary>
    public void MarkDirty(Profile profile)
    {
        if (!Profiles.Contains(profile)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _dirty.Add(profile);
            var now = _time.GetUtcNow();
            _firstDirty ??= now;
            var due = _firstDirty.Value + AutoSaveMaxDelay - now;
            if (due > AutoSaveDelay) due = AutoSaveDelay;
            if (due < TimeSpan.Zero) due = TimeSpan.Zero;
            if (_timer is null) _timer = _time.CreateTimer(_ => _dispatcher.Post(SaveDirty), null, due, Timeout.InfiniteTimeSpan);
            else _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>True while <paramref name="profile"/> has changes waiting to be saved.</summary>
    public bool IsDirty(Profile profile)
    {
        lock (_gate) return _dirty.Contains(profile);
    }

    /// <summary>Snapshots every dirty profile now and writes them in the background. Call on <see cref="Dispatcher"/>'s thread.</summary>
    public void SaveDirty()
    {
        List<Profile> dirty;
        lock (_gate)
        {
            dirty = _dirty.ToList();
            _dirty.Clear();
            StopTimer();
        }
        foreach (var profile in dirty)
        {
            if (!Profiles.Contains(profile)) continue;
            try { Queue(_store.PrepareSave(profile), profile.Name); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                System.Diagnostics.Trace.WriteLine($"azMUD: could not save profile '{profile.Name}': {ex.Message}");
            }
        }
    }

    /// <summary>Saves every dirty profile and waits for all writes (quit).</summary>
    public void Flush()
    {
        SaveDirty();
        try { WhenWritten.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { } // logged by the write
    }

    public void Delete(Profile profile)
    {
        lock (_gate) _dirty.Remove(profile);
        WhenWritten.Wait(TimeSpan.FromSeconds(10)); // a queued write must not bring the file back
        Profiles.Remove(profile);
        _store.Delete(profile);
    }

    public Profile? Find(string name) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The session folder of <paramref name="profile"/> (see <see cref="SessionFolders"/>).</summary>
    public string SessionDirectory(Profile profile) =>
        _store is NativeProfileStore native ? native.FolderOf(profile)
        : (_store as CredentialProfileStore)?.Inner is NativeProfileStore inner ? inner.FolderOf(profile)
        : SessionFolders.For(profile);

    /// <summary>Stops background saving after writing what is left.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Flush();
        lock (_gate)
        {
            _disposed = true;
            StopTimer();
        }
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
        _firstDirty = null;
    }

    private Task Queue(Action write, string name)
    {
        lock (_gate)
        {
            return _writes = _writes.ContinueWith(_ =>
            {
                try
                {
                    write();
                    Interlocked.Increment(ref _writeCount);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.WriteLine($"azMUD: could not write profile '{name}': {ex.Message}");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}
