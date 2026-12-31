using System.Collections.ObjectModel;
using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.Core.Model;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// The zMUD-style character / session list: pick, add, edit, delete and connect profiles. The details are a draft of
/// the selected session (<see cref="ProfileItemViewModel"/>): nothing changes until Save, Revert throws the edits away,
/// and switching to another session, closing or connecting with unsaved edits asks Save / Discard / Cancel. New and
/// Duplicate make a draft that exists only once saved; Delete asks first.
/// </summary>
public sealed partial class SessionsViewModel : ViewModelBase
{
    private readonly ProfileLibrary _library;
    private ProfileItemViewModel? _selected;
    private bool _closing;

    public SessionsViewModel(ProfileLibrary library, Profile? current = null)
    {
        _library = library;
        Profiles = new ObservableCollection<ProfileItemViewModel>(library.Profiles.Select(p => new ProfileItemViewModel(p, library.Credentials, this)));
        Profiles.CollectionChanged += (_, _) => RefreshEntries();
        RefreshEntries();
        Select(Profiles.FirstOrDefault(p => ReferenceEquals(p.Profile, current)) ?? Entries.OfType<ProfileItemViewModel>().FirstOrDefault()
            ?? Profiles.FirstOrDefault());
    }

    public ObservableCollection<ProfileItemViewModel> Profiles { get; }

    /// <summary>cMUD's default packages (<c>%pref(DefPackages)</c>): a new session starts with them.</summary>
    public IReadOnlyList<string> DefaultPackages { get; set; } = [];

    /// <summary>
    /// The session shown in the details. Selecting another one while the draft has unsaved edits asks first (the list keeps
    /// the edited session selected until the question is answered).
    /// </summary>
    public ProfileItemViewModel? SelectedProfile
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            if (_selected is { HasChanges: true } && Profiles.Contains(_selected))
            {
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedProfile)));
                _ = SelectAfterAskingAsync(value);
                return;
            }
            Select(value);
        }
    }

    public bool HasSelection => SelectedProfile is not null;

    // ------------------------------------------------------------------ Prompt for password

    private readonly HashSet<Profile> _unlocked = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Asks for a protected session (Touch ID or the system password, else its password); true when it may be opened or
    /// edited. Set by whoever opens the list; without it the session's password is asked in <see cref="Prompt"/>.
    /// </summary>
    public Func<Profile, SessionAccess, Task<bool>>? Unlock { get; set; }

    /// <summary>The details are shown (a session is selected and not locked).</summary>
    public bool ShowDetails => SelectedProfile is { IsLocked: false };

    /// <summary>The selected session is protected: "Unlock…" instead of its details.</summary>
    public bool ShowLocked => SelectedProfile is { IsLocked: true };

    /// <summary>Unlock… (or a double-click on a locked session): asks, then shows the details.</summary>
    [RelayCommand]
    private Task UnlockSelected() => _selected is { } item ? EnsureUnlockedAsync(item, SessionAccess.Edit) : Task.CompletedTask;

    /// <summary>True when <paramref name="item"/> is not locked, or was unlocked now (it stays unlocked while the list is open).</summary>
    private async Task<bool> EnsureUnlockedAsync(ProfileItemViewModel item, SessionAccess access)
    {
        if (!item.IsLocked) return true;
        var password = _library.EnsurePassword(item.Profile);
        var allowed = Unlock is { } unlock ? await unlock(item.Profile, access)
            : await SessionProtection.UnlockAsync(item.Profile, password, access, null, Prompt is { } prompt ? caption => prompt(caption, "") : null);
        if (!allowed)
        {
            StatusText = $"{item.Profile.Name} is protected: the password was not given.";
            return false;
        }
        _unlocked.Add(item.Profile);
        item.IsLocked = false;
        OnPropertyChanged(nameof(ShowDetails));
        OnPropertyChanged(nameof(ShowLocked));
        NotifyCommands();
        return true;
    }

    /// <summary>The selected session's draft has edits that are not saved.</summary>
    public bool HasUnsavedChanges => _selected is { HasChanges: true } && Profiles.Contains(_selected);

    /// <summary>Raised when the dialog should close; the argument is the profile to connect to (or null).</summary>
    public event Action<Profile?>? CloseRequested;

    /// <summary>The session chosen is to be opened offline (cMUD's "Open session offline"), not connected.</summary>
    public bool OpenOfflineRequested { get; private set; }

    /// <summary>What the dialog chose, once it closed: the session and how to open it, or null.</summary>
    public SessionChoice? Choice { get; private set; }

    /// <summary>Asks for a file to open (title, filters); set by the view.</summary>
    public Func<string, IReadOnlyList<FileFilter>, Task<string?>>? PickFile { get; set; }

    /// <summary>
    /// Asks a question with buttons and returns the index of the button pressed (null: closed); set by the view. Without it,
    /// unsaved edits are saved and deletions go ahead.
    /// </summary>
    public Func<string, IReadOnlyList<string>, Task<int?>>? Ask { get; set; }

    /// <summary>The window may close without asking (nothing unsaved, or Close/Connect already asked).</summary>
    public bool CanCloseNow => _closing || !HasUnsavedChanges;

    /// <summary>What the last import or save did (shown under the list).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; } = "";

    public bool HasStatus => StatusText.Length > 0;

    private void Select(ProfileItemViewModel? item)
    {
        if (item is { IsNew: false })
        {
            var password = _library.EnsurePassword(item.Profile);
            item.LoadStoredPassword(password);
            item.PasswordUnreadable = _library.IsPasswordUnreadable(item.Profile);
            item.IsLocked = SessionProtection.IsProtected(item.Profile, password) && !_unlocked.Contains(item.Profile);
        }
        if (_selected is not null) _selected.PropertyChanged -= OnItemChanged;
        _selected = item;
        if (item is not null) item.PropertyChanged += OnItemChanged;
        if (item is not null) _selectedFolder = null;
        RevealSelected(); // SessionsViewModel.Folders.cs
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(SelectedEntry));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(ShowDetails));
        OnPropertyChanged(nameof(ShowLocked));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        NotifyCommands();
    }

    private async Task SelectAfterAskingAsync(ProfileItemViewModel? target)
    {
        if (!await ResolveChangesAsync()) return;
        Select(target is null || Profiles.Contains(target) ? target : _selected);
    }

    /// <summary>
    /// Settles the selected draft's unsaved edits: asks Save / Discard / Cancel and does it. True when the caller may go on
    /// (nothing was unsaved, or it was saved or discarded).
    /// </summary>
    public async Task<bool> ResolveChangesAsync()
    {
        if (_selected is not { } item || !HasUnsavedChanges) return true;
        var question = item.IsNew
            ? $"Save the new session “{item.Name}”?"
            : $"Save the changes to “{item.Profile.Name}”?";
        var answer = Ask is null ? 0 : await Ask(question, ["Save", "Discard", "Cancel"]);
        switch (answer)
        {
            case 0:
                SaveItem(item);
                return true;
            case 1:
                DiscardItem(item);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Import cMUD Sessions…: reads cMUD's global session list (<c>sessions.db</c>) and adds a session for every entry
    /// not in the list yet (host, port, character; a saved password goes to the credential store).
    /// </summary>
    [RelayCommand]
    private async Task ImportSessions()
    {
        if (PickFile is null) return;
        var path = await PickFile("Import cMUD sessions (sessions.db)", [new FileFilter("cMUD session list", "sessions.db", "*.db"), new FileFilter("All files", "*")]);
        if (path is null || ReadSessions(path) is not { } entries) return;
        // A MUD directory (cMUD's muds.db, or a session list with it in) would fill the list with hundreds of MUDs: ask first.
        var own = entries.Where(e => e.IsOwn).ToList();
        var others = entries.Count - own.Count;
        if (others > MostUnusedSessions)
        {
            if (Ask is null) return;
            var answer = own.Count > 0
                ? await Ask($"{Path.GetFileName(path)} has {own.Count} session{(own.Count == 1 ? "" : "s")} you have used and {others} MUDs you have never connected to "
                            + "(probably cMUD's list of MUDs). Import only yours?", ["Only Mine", "Import All", "Cancel"])
                : await Ask($"{Path.GetFileName(path)} looks like cMUD's list of MUDs, not your sessions: none of its {others} entries has a character or has been connected. "
                            + "Your sessions are in sessions.db. Import the whole list anyway?", ["Don't Import", "Import All"]);
            if (answer == 0 && own.Count > 0) entries = own;
            else if (answer != 1)
            {
                StatusText = "Nothing was imported.";
                return;
            }
        }
        AddSessions(entries, path);
    }

    /// <summary>More sessions than this without a character that were never connected: the file holds a MUD directory.</summary>
    private const int MostUnusedSessions = 20;

    /// <summary>Imports the sessions of a cMUD <c>sessions.db</c>; returns how many were added.</summary>
    public int ImportSessionsFrom(string path) => ReadSessions(path) is { } entries ? AddSessions(entries, path) : 0;

    /// <summary>The file's sessions, or null (and why in the status) when it can't be read.</summary>
    private IReadOnlyList<CmudSessionEntry>? ReadSessions(string path)
    {
        try { return CmudSessionList.Read(path); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            StatusText = $"Import failed: {ex.Message}";
            return null;
        }
    }

    private int AddSessions(IReadOnlyList<CmudSessionEntry> entries, string path)
    {
        var added = CmudSessionList.Import(entries, _library);
        foreach (var profile in added) Profiles.Add(new ProfileItemViewModel(profile, _library.Credentials, this));
        if (added.Count > 0) SelectedProfile = Profiles.First(p => ReferenceEquals(p.Profile, added[0]));
        var skipped = entries.Count - added.Count;
        StatusText = $"Imported {added.Count} session{(added.Count == 1 ? "" : "s")} from {Path.GetFileName(path)}"
                     + (skipped > 0 ? $" ({skipped} already in the list)." : ".");
        return added.Count;
    }

    /// <summary>New: a draft session, added to the list when it is saved.</summary>
    [RelayCommand]
    private async Task Add()
    {
        if (!await ResolveChangesAsync()) return;
        var profile = new Profile { Name = "New Session", Host = "", Port = 23 };
        PackageLoader.SetPaths(profile, DefaultPackages);
        AddDraft(profile);
    }

    /// <summary>Duplicate: a draft copy of the selected session's connection details (not its settings), saved on Save.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Duplicate()
    {
        if (!await ResolveChangesAsync() || _selected is not { } source || !await EnsureUnlockedAsync(source, SessionAccess.Edit)) return;
        var src = source.Profile;
        var copy = new Profile
        {
            Name = src.Name + " (copy)",
            Host = src.Host,
            Port = src.Port,
            Encoding = src.Encoding,
            Character = src.Character,
            MapFile = src.MapFile,
        };
        foreach (var key in new[] { PackageLoader.OptionKey, AutoLog.OptionKey })
            if (src.Options.TryGetValue(key, out var value)) copy.Options[key] = value;
        AddDraft(copy);
    }

    private void AddDraft(Profile profile)
    {
        if (!ShowAll) SessionListFolders.Set(profile, CurrentFolder); // a new session goes in the folder shown
        var item = new ProfileItemViewModel(profile, _library.Credentials, this, isNew: true);
        Profiles.Add(item);
        Select(item);
    }

    /// <summary>Delete: asks, then deletes the session and its settings. A draft that was never saved is just dropped.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Delete()
    {
        if (_selected is not { } item || !await EnsureUnlockedAsync(item, SessionAccess.Edit)) return;
        if (!item.IsNew)
        {
            var answer = Ask is null ? 0
                : await Ask($"Delete the session “{item.Profile.Name}”? Its settings (aliases, triggers, variables…) are deleted too.", ["Delete", "Cancel"]);
            if (answer != 0 || !Profiles.Contains(item)) return;
            _library.Delete(item.Profile);
            StatusText = $"Deleted {item.Profile.Name}.";
        }
        Remove(item);
    }

    private void Remove(ProfileItemViewModel item)
    {
        var index = Profiles.IndexOf(item);
        Profiles.Remove(item);
        if (ReferenceEquals(item, _selected))
            Select(Profiles.Count == 0 ? null : Profiles[Math.Clamp(index, 0, Profiles.Count - 1)]);
    }

    private bool CanSave() => HasUnsavedChanges;

    /// <summary>Save: writes the draft to the session (a new one joins the list) and saves it.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (_selected is { } item) SaveItem(item);
    }

    /// <summary>Revert: throws the draft's edits away (a new session that was never saved is dropped).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Revert()
    {
        if (_selected is { } item) DiscardItem(item);
    }

    private void SaveItem(ProfileItemViewModel item)
    {
        var isNew = item.IsNew;
        item.Commit();
        if (isNew) _library.Add(item.Profile);
        else _library.Save(item.Profile);
        StatusText = $"Saved {item.Profile.Name}.";
        NotifyCommands();
    }

    private void DiscardItem(ProfileItemViewModel item)
    {
        if (item.IsNew) Remove(item);
        else item.Reload();
        NotifyCommands();
    }

    private bool CanConnect() => SelectedProfile is { Host.Length: > 0 } or { IsComposite: true };

    /// <summary>Connect (double-click too): settles unsaved edits first, then closes the dialog and opens the session.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task Connect()
    {
        if (!await ResolveChangesAsync() || _selected is not { IsNew: false } item || item.Profile.Host.Length == 0 && !item.IsComposite) return;
        if (!await EnsureUnlockedAsync(item, SessionAccess.Open)) return;
        Finish(item.Profile, offline: false);
    }

    private bool CanOpenOffline() => HasSelection;

    /// <summary>
    /// Open Offline (cMUD's "Open session offline"): opens the session without connecting, to edit its scripts, look at
    /// its map or read its logs. Settles unsaved edits first.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenOffline))]
    private async Task OpenOffline()
    {
        if (!await ResolveChangesAsync() || _selected is not { IsNew: false } item) return;
        if (!await EnsureUnlockedAsync(item, SessionAccess.Open)) return;
        Finish(item.Profile, offline: true);
    }

    private void Finish(Profile profile, bool offline)
    {
        _closing = true;
        OpenOfflineRequested = offline;
        Choice = new SessionChoice(profile, offline);
        CloseRequested?.Invoke(profile);
    }

    /// <summary>Edit › Notes (a double-click on the notes under the list): the selected session's notes in the details.</summary>
    public event Action? EditNotesRequested;

    [RelayCommand]
    private void EditNotes()
    {
        if (_selected is not null) EditNotesRequested?.Invoke();
    }

    /// <summary>Asks for the session's icon (an image file; cMUD's Image file); null when cancelled.</summary>
    internal Task<string?> PickIconAsync() =>
        PickFile?.Invoke("Session icon", [new FileFilter("Images", "*.png", "*.gif", "*.jpg", "*.jpeg", "*.bmp"), new FileFilter("All files", "*")])
        ?? Task.FromResult<string?>(null);

    /// <summary>Close (and the window's close button): settles unsaved edits first.</summary>
    [RelayCommand]
    private async Task Close()
    {
        if (!await ResolveChangesAsync()) return;
        _closing = true;
        CloseRequested?.Invoke(null);
    }

    /// <summary>Saves every draft with unsaved edits (no questions).</summary>
    public void SaveChanges()
    {
        foreach (var item in Profiles.Where(p => p.HasChanges).ToList()) SaveItem(item);
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(ProfileItemViewModel.HasChanges) or nameof(ProfileItemViewModel.Host))
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        ConnectCommand.NotifyCanExecuteChanged();
        OpenOfflineCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// A draft of a <see cref="Profile"/>'s connection details for the sessions dialog: edits stay in the draft until
/// <see cref="Commit"/> (Save) and <see cref="Reload"/> (Revert) throws them away. <see cref="HasChanges"/> compares the
/// draft with the values it was loaded with, so changing a field back leaves nothing to save.
/// </summary>
public sealed partial class ProfileItemViewModel : ViewModelBase
{
    private readonly ICredentialStore? _credentials;
    private readonly SessionsViewModel? _owner;
    private Fields _loaded;
    private string _name = "", _host = "", _encoding = "utf-8";
    private int _port;
    private string? _character, _password, _mapFile, _icon;
    private string _notes = "";
    private bool _savePassword, _autoLogin, _detectLogin, _promptPassword;

    public ProfileItemViewModel(Profile profile, ICredentialStore? credentials = null, SessionsViewModel? owner = null, bool isNew = false)
    {
        Profile = profile;
        _credentials = credentials;
        _owner = owner;
        IsNew = isNew;
        Load();
    }

    public Profile Profile { get; }

    /// <summary>A New or Duplicate draft: it joins the list of saved sessions on Save.</summary>
    public bool IsNew { get; private set; }

    /// <summary>The values a draft compares with (what was loaded or last saved).</summary>
    private readonly record struct Fields(string Name, string Host, int Port, string Encoding, string? Character, string? Password,
        bool SavePassword, bool AutoLogin, bool DetectLogin, string? MapFile, string? Icon, string Notes, bool PromptPassword);

    private Fields Current => new(_name, _host, _port, _encoding, _character, _password, _savePassword, _autoLogin, _detectLogin, _mapFile,
        _icon, _notes, _promptPassword);

    /// <summary>Something differs from the saved session (always true for a draft that was never saved).</summary>
    public bool HasChanges => IsNew || Current != _loaded;

    private void Load()
    {
        var p = Profile;
        _name = p.Name;
        _host = p.Host;
        _port = p.Port;
        _encoding = p.Encoding;
        _character = p.Character;
        _password = p.Password;
        _savePassword = p.SavePassword;
        _autoLogin = AutoLog.IsEnabled(p);
        _detectLogin = false;
        _mapFile = p.MapFile;
        _icon = p.SessionIcon;
        _notes = SessionNotes.Get(p);
        _promptPassword = SessionProtection.IsEnabled(p);
        _iconImage = null;
        _iconLoadedFor = null;
        _loaded = Current;
    }

    /// <summary>The saved password was read on demand: show it, unless the draft is already being edited.</summary>
    public void LoadStoredPassword(string? password)
    {
        if (HasChanges || _loaded.Password == password) return;
        _password = password;
        _loaded = _loaded with { Password = password };
        OnPropertyChanged(nameof(Password));
    }

    /// <summary>Revert: the draft shows the saved session again.</summary>
    public void Reload()
    {
        Load();
        OnPropertyChanged(string.Empty); // every property
    }

    /// <summary>Save: writes the edited fields to <see cref="Profile"/> (the caller persists it).</summary>
    public void Commit()
    {
        var now = Current;
        var was = IsNew ? default : _loaded;
        var p = Profile;
        if (IsNew || now.Name != was.Name) p.Name = now.Name;
        if (IsNew || now.Host != was.Host) p.Host = now.Host;
        if (IsNew || now.Port != was.Port) p.Port = now.Port;
        if (IsNew || now.Encoding != was.Encoding) p.Encoding = now.Encoding;
        if (IsNew || now.Character != was.Character) p.Character = now.Character;
        if (IsNew || now.Password != was.Password) p.Password = now.Password;
        if (IsNew || now.SavePassword != was.SavePassword) p.SavePassword = now.SavePassword;
        if (IsNew || now.MapFile != was.MapFile) p.MapFile = now.MapFile;
        if (IsNew || now.Icon != was.Icon) p.SessionIcon = now.Icon;
        if (IsNew || now.Notes != was.Notes) SessionNotes.Set(p, now.Notes);
        if (IsNew || now.PromptPassword != was.PromptPassword) SessionProtection.SetEnabled(p, now.PromptPassword);
        if (now.AutoLogin != (IsNew ? AutoLog.IsEnabled(p) : was.AutoLogin)) AutoLog.SetEnabled(p, now.AutoLogin);
        if (now.DetectLogin) AutoLog.DetectOnNextConnection(p);
        IsNew = false;
        _detectLogin = false;
        _loaded = Current;
        OnPropertyChanged(string.Empty);
    }

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        OnPropertyChanged(nameof(HasChanges));
        return true;
    }

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Initial));
        }
    }

    public string Host
    {
        get => _host;
        set
        {
            if (!Set(ref _host, (value ?? "").Trim())) return;
            OnPropertyChanged(nameof(Address));
            OnHostEdited();
        }
    }

    /// <summary>The host or port changed: an earlier Lookup or Ping result no longer applies.</summary>
    partial void OnHostEdited();

    public decimal? Port
    {
        get => _port;
        set
        {
            if (!Set(ref _port, (int)Math.Clamp(value ?? 23, 1, 65535))) return;
            OnPropertyChanged(nameof(Address));
            OnHostEdited();
        }
    }

    public string Encoding
    {
        get => _encoding;
        set => Set(ref _encoding, value ?? "utf-8");
    }

    public string? Character
    {
        get => _character;
        set
        {
            if (Set(ref _character, string.IsNullOrEmpty(value) ? null : value)) OnAutoLogChanged();
        }
    }

    /// <summary>The character's password (kept in the credential store when <see cref="SavePassword"/> is on).</summary>
    public string? Password
    {
        get => _password;
        set
        {
            if (!Set(ref _password, string.IsNullOrEmpty(value) ? null : value)) return;
            OnAutoLogChanged();
            OnPropertyChanged(nameof(CanPromptPassword));
        }
    }

    /// <summary>
    /// cMUD's "Prompt for password": "When a password is set for this session, enabling this option will require that the
    /// password be entered into a popup window before this session can be edited or opened" (Touch ID or the Mac's password
    /// on macOS). Saved with Save.
    /// </summary>
    public bool PromptPassword
    {
        get => _promptPassword;
        set => Set(ref _promptPassword, value);
    }

    /// <summary>Only a session with a password can be protected.</summary>
    public bool CanPromptPassword => !string.IsNullOrEmpty(_password);

    /// <summary>The session is protected and not unlocked yet: its details are hidden until Unlock.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set => SetProperty(ref _isLocked, value);
    }

    private bool _isLocked;

    /// <summary>Save the password (in the macOS Keychain, the Windows Credential Manager or the Secret Service).</summary>
    public bool SavePassword
    {
        get => _savePassword && CanSavePassword;
        set => Set(ref _savePassword, value);
    }

    /// <summary>
    /// The saved password is in the credential store but this build could not read it (the Keychain's prompt was denied):
    /// typing it again and saving stores it anew.
    /// </summary>
    public bool PasswordUnreadable
    {
        get => _passwordUnreadable;
        set
        {
            if (Set(ref _passwordUnreadable, value)) OnPropertyChanged(nameof(PasswordNote));
        }
    }

    private bool _passwordUnreadable;

    /// <summary>Shown under the password when <see cref="PasswordUnreadable"/>.</summary>
    public string PasswordNote => PasswordUnreadable
        ? $"The {_credentials?.Name ?? "password store"} did not let azMUD read the saved password. Type it again and Save to store it for this version of azMUD."
        : "";

    /// <summary>The platform has a credential store; otherwise passwords are only kept while azMUD runs.</summary>
    public bool CanSavePassword => _credentials?.IsAvailable == true;

    public string SavePasswordText => CanSavePassword ? $"Save the password in the {_credentials!.Name}" : "Passwords cannot be saved (no password store on this system)";

    public string? MapFile
    {
        get => _mapFile;
        set => Set(ref _mapFile, string.IsNullOrEmpty(value) ? null : value);
    }

    public string Address => IsComposite ? CompositeSummary : _host.Length == 0 ? "(no host)" : $"{_host}:{_port}";

    // ------------------------------------------------------------------ icon, notes, composite

    /// <summary>
    /// The session's icon (cMUD's Image file, <see cref="Profile.SessionIcon"/>): an image file, absolute or in the session's
    /// folder. A cMUD built-in image name (<c>cmudicon</c>) or a missing file shows the session's initial instead.
    /// </summary>
    public string? SessionIcon
    {
        get => _icon;
        set
        {
            if (Set(ref _icon, string.IsNullOrWhiteSpace(value) ? null : value.Trim()))
            {
                OnPropertyChanged(nameof(IconImage));
                OnPropertyChanged(nameof(HasIconImage));
            }
        }
    }

    private Avalonia.Media.Imaging.Bitmap? _iconImage;
    private string? _iconLoadedFor;

    /// <summary>The icon's image (32×32 in the list), or null.</summary>
    public Avalonia.Media.Imaging.Bitmap? IconImage
    {
        get
        {
            var path = SessionIcons.Resolve(Profile, _icon);
            if (path == _iconLoadedFor) return _iconImage;
            _iconLoadedFor = path;
            _iconImage = path is null ? null : SessionIcons.Load(path);
            return _iconImage;
        }
    }

    public bool HasIconImage => IconImage is not null;

    /// <summary>Browse… for the icon (an image file).</summary>
    [RelayCommand]
    private async Task BrowseIcon()
    {
        if (_owner is null) return;
        if (await _owner.PickIconAsync() is { } path) SessionIcon = path;
    }

    /// <summary>The first letter of the name, shown when there is no icon image.</summary>
    public string Initial => _name.Trim() is { Length: > 0 } n ? n[..1].ToUpperInvariant() : "?";

    /// <summary>The session's notes (cMUD's Notes tab), shown under the list when it is selected.</summary>
    public string Notes
    {
        get => _notes;
        set
        {
            if (Set(ref _notes, (value ?? "").ReplaceLineEndings("\n"))) OnPropertyChanged(nameof(HasNotes));
        }
    }

    public bool HasNotes => _notes.Trim().Length > 0;

    /// <summary>A composite session (File › Save Session As…): it opens several sessions together.</summary>
    public bool IsComposite => MainWindowViewModel.IsComposite(Profile);

    /// <summary>What a composite session opens.</summary>
    public string CompositeSummary => IsComposite
        ? "Opens " + string.Join(", ", MainWindowViewModel.CompositeMembers(Profile).Select(m => m.Offline ? m.Name + " (offline)" : m.Name))
        : "";

    public int SettingCount => Profile.Root.Descendants().Count();

    public static IReadOnlyList<string> Encodings { get; } = ["utf-8", "iso-8859-1", "windows-1252", "ascii", "cp437","gb18030"];

    // ------------------------------------------------------------------ AutoLog

    /// <summary>
    /// "Log in automatically": enables the session's AutoLog class (its triggers send the character and password when the
    /// MUD asks) and, while both are blank, the detection of the login that creates it. On unless turned off, as in cMUD.
    /// </summary>
    public bool AutoLogin
    {
        get => _autoLogin;
        set
        {
            if (Set(ref _autoLogin, value)) OnAutoLogChanged();
        }
    }

    private bool BlankCredentials => string.IsNullOrEmpty(_character) && string.IsNullOrEmpty(_password);

    /// <summary>What auto-login will do for this session (under the checkbox).</summary>
    public string AutoLogStatus
    {
        get
        {
            if (!AutoLogin) return "Off: the AutoLog class is disabled and logins are not detected.";
            var cls = AutoLog.FindClass(Profile);
            var triggers = cls?.Descendants().OfType<Trigger>().ToList() ?? [];
            if (triggers.Count > 0)
            {
                var shown = string.Join(", ", triggers.Take(3).Select(t => $"{t.Pattern} → {t.Script}"));
                return $"AutoLog class: {shown}{(triggers.Count > 3 ? ", …" : "")}. It turns itself off after {AutoLog.MaxCommands} commands.";
            }
            if (!BlankCredentials) return "An AutoLog class for the usual name and password prompts is created when you connect.";
            if (_detectLogin || Profile.Options.ContainsKey(AutoLog.DetectKey) && !AutoLog.IsNever(Profile))
                return "azMUD will watch your next login and offer to create the AutoLog triggers.";
            if (AutoLog.IsNever(Profile)) return "Login detection is off for this session.";
            return "Leave the character and password blank and azMUD watches your second login (the first is usually character "
                   + "creation), then offers to create the AutoLog triggers.";
        }
    }

    /// <summary>Detection can be (re)started: auto-login is on and the character and password are blank.</summary>
    public bool CanDetectLogin => AutoLogin && BlankCredentials && !_detectLogin
                                  && (AutoLog.IsNever(Profile) || !Profile.Options.ContainsKey(AutoLog.DetectKey));

    /// <summary>"Detect My Next Login" (saved with Save): clears "Never" and watches the next login, even the first one.</summary>
    [RelayCommand(CanExecute = nameof(CanDetectLogin))]
    private void DetectLogin()
    {
        if (Set(ref _detectLogin, true)) OnAutoLogChanged();
    }

    private void OnAutoLogChanged()
    {
        OnPropertyChanged(nameof(AutoLogStatus));
        OnPropertyChanged(nameof(CanDetectLogin));
        DetectLoginCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ packages

    /// <summary>
    /// The packages the session loads (<see cref="PackageLoader"/>, kept in the profile). They are managed in the package
    /// editor (Load / New / Unload / Library); the sessions dialog only says which they are.
    /// </summary>
    public string PackagesSummary => PackageLoader.GetPaths(Profile) is { Count: > 0 } paths
        ? string.Join(", ", paths.Select(PackageLoader.NameOf)) + " — manage them in the Package Editor"
        : "None. Load, create and share packages in the Package Editor.";
}
