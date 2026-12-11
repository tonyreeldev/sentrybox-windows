using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;
using SentryBox.Core.Files;

namespace SentryBox.App.ViewModels;

/// <summary>Una pregunta en línea (barra sobre la lista o el editor): texto, campo opcional y botones.</summary>
public sealed partial class InlinePrompt(string title, string? detail, IReadOnlyList<PromptButton> buttons, string? input = null)
    : ObservableObject
{
    public string Title { get; } = title;
    public string? Detail { get; } = detail;
    public IReadOnlyList<PromptButton> Buttons { get; } = buttons;
    public bool HasInput { get; } = input is not null;
    [ObservableProperty] public partial string Input { get; set; } = input ?? "";
}

public sealed class PromptButton(string label, Action run, bool primary = false, bool danger = false)
{
    public string Label { get; } = label;
    public bool Primary { get; } = primary;
    public bool Danger { get; } = danger;
    public bool Plain => !Primary && !Danger;
    public IRelayCommand Command { get; } = new RelayCommand(run);
}

public enum UploadChoice { Replace, Skip, ReplaceAll, SkipAll }

/// <summary>Una fila del explorador.</summary>
public sealed class EntryRow(RemoteEntry entry)
{
    public RemoteEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsSymlink => Entry.IsSymlink;
    public bool CanDownload => !Entry.IsDirectory;
    public FileKind Kind { get; } = FileKinds.Of(entry.Name, entry.IsDirectory);
    public string Icon => FilesLook.Icon(Kind);
    public IBrush IconBrush => FilesLook.Brush(Kind);
    public string SizeText => Entry.IsDirectory ? "—" : FilesLook.Size(Entry.Size);
    public string Permissions => Entry.Permissions;
    public string ModifiedText => FilesLook.Modified(Entry.Modified);
    public string ActionText => Entry.IsDirectory ? "Abrir" : FileKinds.OpensInEditor(Entry.Name) ? "Editar" : "Descargar";
}

public static class FilesLook
{
    public static string Icon(FileKind kind) => kind switch
    {
        FileKind.Folder => Icons.Folder,
        FileKind.Config => Icons.Settings,
        FileKind.Code => Icons.Code,
        FileKind.Data => Icons.DataObject,
        FileKind.Document => Icons.Article,
        FileKind.Archive => Icons.Inventory2,
        FileKind.Image => Icons.Image,
        FileKind.Backup => Icons.History,
        _ => Icons.Draft,
    };

    private static readonly Dictionary<FileKind, IBrush> Brushes = new()
    {
        [FileKind.Folder] = new SolidColorBrush(Color.Parse("#FB923C")),
        [FileKind.Config] = new SolidColorBrush(Color.Parse("#60A5FA")),
        [FileKind.Code] = new SolidColorBrush(Color.Parse("#4ADE80")),
        [FileKind.Data] = new SolidColorBrush(Color.Parse("#FACC15")),
        [FileKind.Document] = new SolidColorBrush(Color.Parse("#A1A7B8")),
        [FileKind.Archive] = new SolidColorBrush(Color.Parse("#E879F9")),
        [FileKind.Image] = new SolidColorBrush(Color.Parse("#2DD4BF")),
        [FileKind.Backup] = new SolidColorBrush(Color.Parse("#5A6175")),
        [FileKind.Other] = new SolidColorBrush(Color.Parse("#A1A7B8")),
    };

    public static IBrush Brush(FileKind kind) => Brushes[kind];

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.#} GB",
    };

    /// <summary>"Hoy, 07:40", "Ayer, 18:04", "05 dic, 19:12" o "05 dic 2025".</summary>
    public static string Modified(DateTimeOffset? when)
    {
        if (when is not { } w) return "—";
        var local = w.ToLocalTime();
        var today = DateTime.Today;
        var es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
        if (local.Date == today) return $"Hoy, {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"Ayer, {local:HH:mm}";
        var month = es.DateTimeFormat.GetAbbreviatedMonthName(local.Month).TrimEnd('.');
        return local.Year == today.Year ? $"{local:dd} {month}, {local:HH:mm}" : $"{local:dd} {month} {local.Year}";
    }
}

/// <summary>Pestaña Archivos (SFTP) de un servidor: explorador y, encima, el editor del archivo abierto.</summary>
public sealed partial class FilesTabViewModel : TabViewModel
{
    private readonly ReconnectingRemoteFiles _files;
    private readonly List<string> _history = [];
    private readonly List<string> _future = [];
    private IReadOnlyList<RemoteEntry> _entries = [];
    private bool _started;

    public Server Server { get; private set; }
    public IRemoteFiles Files => _files;

    public FilesTabViewModel(MainViewModel owner, Server server, Func<CancellationToken, Task<IRemoteFiles>> open) : base(owner)
    {
        Server = server;
        _files = new ReconnectingRemoteFiles(open);
    }

    public override string Title => Server.Name;
    public override string Badge => "SFTP";
    public override bool IsLocal => false;
    public override string Icon => Icons.FolderShared;
    public override string HeaderText => $"SFTP — {Server.Name}";
    public override string FooterText => $"{Address} · {Rows.Count} elementos";
    public string Address => Server.Ssh is { } s ? $"{s.User}@{Server.Host}" : Server.Host;
    public bool IsWindows => Server.Os == ServerOS.Windows;

    /// <summary>Dónde quedan las descargas (Descargas del usuario).</summary>
    public string DownloadsDir { get; set; } = KnownFolders.Downloads;

    public ObservableCollection<EntryRow> Rows { get; } = [];

    [ObservableProperty] public partial string Path { get; private set; } = "";
    [ObservableProperty] public partial string PathInput { get; set; } = "";
    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool CanRetry { get; private set; }
    [ObservableProperty] public partial string? LastDownload { get; private set; }
    [ObservableProperty] public partial string? Transfer { get; private set; }
    [ObservableProperty] public partial InlinePrompt? Prompt { get; set; }
    [ObservableProperty] public partial EditorViewModel? Editor { get; private set; }
    [ObservableProperty] public partial EntryRow? SelectedRow { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortName), nameof(SortSize), nameof(SortModified))]
    public partial SortKey SortKey { get; private set; } = SortKey.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortName), nameof(SortSize), nameof(SortModified))]
    public partial bool Ascending { get; private set; } = true;

    private string Arrow => Ascending ? " ↑" : " ↓";
    public string SortName => "Nombre" + (SortKey == SortKey.Name ? Arrow : "");
    public string SortSize => "Tamaño" + (SortKey == SortKey.Size ? Arrow : "");
    public string SortModified => "Modificado" + (SortKey == SortKey.Modified ? Arrow : "");

    public bool CanGoBack => _history.Count > 0;
    public bool CanGoForward => _future.Count > 0;
    public bool CanGoUp => Path is not ("" or "/");
    public bool HasEditor => Editor is not null;
    public bool ShowBrowser => Editor is null;
    public bool HasError => Error is not null;
    public bool HasPrompt => Prompt is not null;
    public bool IsEmpty => !IsLoading && Error is null && Rows.Count == 0 && Path != "";

    partial void OnErrorChanged(string? value) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(IsEmpty)); }
    partial void OnPromptChanged(InlinePrompt? value) => OnPropertyChanged(nameof(HasPrompt));
    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));
    partial void OnEditorChanged(EditorViewModel? value)
    {
        OnPropertyChanged(nameof(HasEditor));
        OnPropertyChanged(nameof(ShowBrowser));
    }

    partial void OnPathChanged(string value)
    {
        PathInput = value;
        OnPropertyChanged(nameof(CanGoUp));
    }

    // ── Navegación ──

    public async Task Start()
    {
        if (_started) return;
        _started = true;
        IsLoading = true;
        try { await Go(await _files.Home(), record: false); }
        catch (Exception e) { Report(e, "abrir", "~"); }
        finally { IsLoading = false; }
    }

    public Task GoTo(string path) => Go(path, record: true);

    /// <summary>Un fallo deja la carpeta y la lista como estaban.</summary>
    private async Task Go(string newPath, bool record)
    {
        var target = string.IsNullOrWhiteSpace(newPath) ? "/" : newPath.Trim();
        IsLoading = true;
        try
        {
            var list = await _files.List(target);
            if (record && Path != "" && Path != target)
            {
                _history.Add(Path);
                _future.Clear();
            }
            Path = target;
            _entries = list;
            ApplySort();
            Error = null;
            CanRetry = false;
        }
        catch (Exception e)
        {
            Report(e, "abrir", RemotePath.Name(target) is { Length: > 0 } n ? n : target);
            PathInput = Path;
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
        }
    }

    [RelayCommand]
    private async Task Back()
    {
        if (_history.Count == 0) return;
        var previous = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        var current = Path;
        await Go(previous, record: false);
        if (Path == previous) _future.Add(current); else _history.Add(previous);
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    [RelayCommand]
    private async Task Forward()
    {
        if (_future.Count == 0) return;
        var next = _future[^1];
        _future.RemoveAt(_future.Count - 1);
        var current = Path;
        await Go(next, record: false);
        if (Path == next) _history.Add(current); else _future.Add(next);
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    [RelayCommand] private async Task Up() { if (CanGoUp) await GoTo(RemotePath.Parent(Path)); }

    [RelayCommand]
    private async Task Home()
    {
        try { await GoTo(await _files.Home()); }
        catch (Exception e) { Report(e, "abrir", "~"); }
    }

    [RelayCommand] public Task Reload() => _started ? Go(Path == "" ? "/" : Path, record: false) : Start();

    [RelayCommand] private Task GoToInput() => GoTo(PathInput);

    [RelayCommand]
    private void Sort(string key)
    {
        var k = Enum.Parse<SortKey>(key);
        if (k == SortKey) Ascending = !Ascending;
        else { SortKey = k; Ascending = true; }
        ApplySort();
    }

    private void ApplySort()
    {
        Rows.Clear();
        foreach (var e in EntrySort.Sorted(_entries, SortKey, Ascending)) Rows.Add(new EntryRow(e));
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public string FullPath(EntryRow row) => RemotePath.Join(Path, row.Name);

    // ── Abrir ──

    [RelayCommand]
    public async Task Open(EntryRow? row)
    {
        if (row is null) return;
        var target = FullPath(row);
        if (row.IsDirectory) { await GoTo(target); return; }
        if (row.IsSymlink)
        {
            try
            {
                if (await _files.IsDirectory(target)) { await GoTo(target); return; }
            }
            catch
            {
                Error = $"«{row.Name}» apunta a algo que no existe o no se puede abrir";
                return;
            }
        }
        if (FileKinds.OpensInEditor(row.Name)) await Edit(target);
        else await Download(row);
    }

    public async Task Edit(string path)
    {
        var editor = new EditorViewModel(this, path, _files);
        Editor = editor;
        await editor.Load();
    }

    public void CloseEditor()
    {
        Editor = null;
        _ = Reload();
    }

    // ── Transferencias ──

    /// <summary>"nombre (2).ext" si ya existe en la carpeta local.</summary>
    public static string UniqueLocalPath(string name, string dir)
    {
        var path = System.IO.Path.Combine(dir, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        for (var n = 2; ; n++)
        {
            path = System.IO.Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    [RelayCommand]
    public async Task Download(EntryRow? row)
    {
        if (row is null || row.IsDirectory) return;
        var local = UniqueLocalPath(row.Name, DownloadsDir);
        Transfer = $"Descargando {row.Name}…";
        try
        {
            await _files.DownloadTo(FullPath(row), local);
            LastDownload = local;
            Error = null;
        }
        catch (Exception e) { Report(e, "descargar", row.Name); }
        finally { Transfer = null; }
    }

    [RelayCommand]
    private void ShowDownload()
    {
        if (LastDownload is { } path && File.Exists(path))
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    /// <summary>Sube archivos o carpetas locales a la carpeta actual; pregunta antes de reemplazar.</summary>
    public async Task Upload(IReadOnlyList<string> localPaths)
    {
        UploadChoice? always = null;
        var dir = Path; // la de al empezar, aunque se navegue mientras sube
        var existing = Rows.Select(r => r.Name).ToHashSet();
        foreach (var local in localPaths)
        {
            var name = System.IO.Path.GetFileName(local.TrimEnd('\\', '/'));
            if (existing.Contains(name))
            {
                var choice = always ?? await AskReplace(name);
                if (choice == UploadChoice.ReplaceAll) always = UploadChoice.Replace;
                if (choice == UploadChoice.SkipAll) always = UploadChoice.Skip;
                if (choice is UploadChoice.Skip or UploadChoice.SkipAll) continue;
            }
            Transfer = $"Subiendo {name}…";
            try { await _files.UploadFrom(local, RemotePath.Join(dir, name)); }
            catch (Exception e) { Report(e, "subir", name); }
        }
        Transfer = null;
        await Reload();
    }

    private Task<UploadChoice> AskReplace(string name)
    {
        var tcs = new TaskCompletionSource<UploadChoice>();
        void Answer(UploadChoice c) { Prompt = null; tcs.TrySetResult(c); }
        Prompt = new InlinePrompt($"Ya existe «{name}» en esta carpeta", null,
        [
            new("Omitir todos", () => Answer(UploadChoice.SkipAll)),
            new("Omitir", () => Answer(UploadChoice.Skip)),
            new("Reemplazar todos", () => Answer(UploadChoice.ReplaceAll)),
            new("Reemplazar", () => Answer(UploadChoice.Replace), primary: true),
        ]);
        return tcs.Task;
    }

    // ── Cambios ──

    private static bool ValidName(string name) => name.Length > 0 && !name.Contains('/') && name is not ("." or "..");

    private void AskName(string title, string initial, Func<string, Task> run, string action)
    {
        InlinePrompt? prompt = null;
        prompt = new InlinePrompt(title, null,
        [
            new("Cancelar", () => Prompt = null),
            new(action, () =>
            {
                var name = prompt!.Input.Trim();
                Prompt = null;
                if (ValidName(name)) _ = run(name);
                else if (name.Length > 0) Error = $"El nombre «{name}» no es válido";
            }, primary: true),
        ], initial);
        Prompt = prompt;
    }

    [RelayCommand]
    private void Rename(EntryRow? row)
    {
        if (row is null) return;
        AskName($"Renombrar «{row.Name}»", row.Name, async name =>
        {
            if (name == row.Name) return;
            try { await _files.Rename(FullPath(row), RemotePath.Join(Path, name)); }
            catch (Exception e) { Report(e, "renombrar", row.Name); }
            await Reload();
        }, "Renombrar");
    }

    [RelayCommand]
    private void Delete(EntryRow? row)
    {
        if (row is null) return;
        Prompt = new InlinePrompt(
            row.IsDirectory ? $"¿Borrar la carpeta «{row.Name}» y todo su contenido?" : $"¿Borrar «{row.Name}»?",
            "No se puede deshacer.",
            [
                new("Cancelar", () => Prompt = null),
                new("Borrar", () =>
                {
                    Prompt = null;
                    _ = DeleteNow(row);
                }, danger: true),
            ]);
    }

    private async Task DeleteNow(EntryRow row)
    {
        try
        {
            if (row.IsDirectory && !row.IsSymlink) await _files.RemoveRecursively(FullPath(row));
            else await _files.Remove(FullPath(row));
        }
        catch (Exception e) { Report(e, "borrar", row.Name); }
        await Reload();
    }

    [RelayCommand]
    private void NewFolder() => AskName("Nueva carpeta", "", async name =>
    {
        try { await _files.MakeDirectory(RemotePath.Join(Path, name)); }
        catch (Exception e) { Report(e, "crear", name); }
        await Reload();
    }, "Crear");

    /// <summary>Crea un archivo vacío (0600 si guarda secretos) y lo abre en el editor.</summary>
    [RelayCommand]
    private void NewFile() => AskName("Nuevo archivo", "", async name =>
    {
        var target = RemotePath.Join(Path, name);
        try
        {
            if (await RemoteSave.Save([], target, null, _files) is SaveOutcome.Saved) await Edit(target);
            else Error = $"Ya existe «{name}» en esta carpeta";
        }
        catch (Exception e) { Report(e, "crear", name); }
    }, "Crear");

    /// <summary>La vista copia al portapapeles.</summary>
    public event EventHandler<string>? CopyRequested;

    [RelayCommand] private void CopyPath(EntryRow? row) { if (row is not null) CopyRequested?.Invoke(this, FullPath(row)); }

    [RelayCommand] private void DismissError() => Error = null;

    public void Report(Exception error, string action, string name)
    {
        if (error is RemoteFilesException e)
        {
            Error = e.UserMessage(action, name, Server.Name);
            CanRetry = e.Kind == RemoteFilesErrorKind.ConnectionLost;
        }
        else if (error is SshConnectException or OperationCanceledException)
        {
            Error = error is OperationCanceledException ? "Conexión cancelada." : error.Message;
            CanRetry = true;
        }
        else
        {
            Error = $"No se pudo {action} «{name}»: {error.Message}";
            CanRetry = false;
        }
    }

    public override void Shutdown() => _files.Dispose();
}

public static class KnownFolders
{
    /// <summary>Carpeta Descargas del usuario (FOLDERID_Downloads), o la de perfil si no se puede leer.</summary>
    public static string Downloads
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders");
                if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string path && Directory.Exists(path)) return path;
            }
            catch { /* se usa la de perfil */ }
            var fallback = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            return Directory.Exists(fallback) ? fallback : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
    }
}

/// <summary>Un archivo de texto remoto abierto en el editor.</summary>
public sealed partial class EditorViewModel(FilesTabViewModel owner, string path, IRemoteFiles files) : ObservableObject
{
    public const string NotEditableMessage = "Este archivo no se puede editar aquí (binario o mayor de 5 MB). ¿Descargarlo?";

    private TextDocument? _document;
    private byte[]? _original;

    public string FilePath { get; } = path;
    public string Name => RemotePath.Name(FilePath);
    public FilesTabViewModel Owner { get; } = owner;

    [ObservableProperty] public partial bool IsLoading { get; private set; } = true;
    [ObservableProperty] public partial bool IsEditing { get; private set; }
    [ObservableProperty] public partial string? Failure { get; private set; }
    [ObservableProperty] public partial bool NotEditable { get; private set; }
    [ObservableProperty] public partial string Permissions { get; private set; } = "";
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial bool IsSaving { get; private set; }
    [ObservableProperty] public partial bool ShowBackups { get; set; }
    [ObservableProperty] public partial InlinePrompt? Prompt { get; set; }
    [ObservableProperty] public partial string Cursor { get; set; } = "Línea 1, Col 1";
    public ObservableCollection<BackupRow> Backups { get; } = [];

    /// <summary>Diferencias que se muestran en el panel (título y líneas); null = cerrado.</summary>
    [ObservableProperty] public partial DiffViewModel? Diff { get; set; }

    public string OriginalText { get; private set; } = "";
    private string _text = "";

    /// <summary>Lo pone la vista a cada cambio del editor.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(ChangesLine));
            OnPropertyChanged(nameof(HeaderName));
        }
    }

    /// <summary>La vista reemplaza el contenido del editor (al cargar o restaurar).</summary>
    public event EventHandler<string>? TextReplaced;

    public bool IsDirty => _text != OriginalText;
    public bool HasPrompt => Prompt is not null;
    public bool HasFailure => Failure is not null;
    public bool HasDiff => Diff is not null;
    public bool HasBackups => Backups.Count > 0;
    public string HeaderName => IsDirty ? Name + " ●" : Name;
    public int IndentSize => _document?.IndentSpaces ?? 4;
    public bool UsesTabs => _document is { IndentSpaces: null };
    public bool IsWindows => Owner.IsWindows;

    partial void OnPromptChanged(InlinePrompt? value) => OnPropertyChanged(nameof(HasPrompt));
    partial void OnFailureChanged(string? value) => OnPropertyChanged(nameof(HasFailure));
    partial void OnDiffChanged(DiffViewModel? value) => OnPropertyChanged(nameof(HasDiff));

    public string StatusLine => string.Join(" · ", new[] { Language, _document?.Label, Permissions is "" ? null : Permissions }.OfType<string>());

    public string Language => SyntaxNames.DisplayName(Name);

    public string? ChangesLine
    {
        get
        {
            if (!IsDirty) return null;
            var n = LineDiff.ChangedLines(OriginalText, _text);
            return n == 1 ? "1 línea modificada" : $"{n} líneas modificadas";
        }
    }

    public async Task Load()
    {
        IsLoading = true;
        IsEditing = false;
        Failure = null;
        NotEditable = false;
        try
        {
            var data = await files.Download(FilePath);
            Permissions = (await files.Stat(FilePath))?.Permissions ?? "";
            var (status, doc) = TextDocument.Decode(data, Name);
            if (status != TextDocument.DecodeStatus.Text || doc is null)
            {
                NotEditable = true;
                return;
            }
            _document = doc;
            _original = data;
            OriginalText = doc.Text;
            _text = doc.Text;
            TextReplaced?.Invoke(this, doc.Text);
            IsEditing = true;
            RaiseAll();
            await ReloadBackups();
        }
        catch (RemoteFilesException e) { Failure = e.UserMessage("abrir", Name, Owner.Server.Name); }
        catch (Exception e) { Failure = $"No se pudo abrir «{Name}»: {e.Message}"; }
        finally { IsLoading = false; }
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ChangesLine));
        OnPropertyChanged(nameof(HeaderName));
        OnPropertyChanged(nameof(StatusLine));
        OnPropertyChanged(nameof(IndentSize));
        OnPropertyChanged(nameof(UsesTabs));
    }

    [RelayCommand] private Task Save() => SaveNow(force: false, skipBackup: false);

    public async Task<bool> SaveNow(bool force, bool skipBackup)
    {
        if (_document is not { } doc || IsSaving) return false;
        IsSaving = true;
        try
        {
            var edited = doc with { Text = _text };
            var data = edited.Encoded();
            switch (await RemoteSave.Save(data, FilePath, _original, files, force, skipBackup))
            {
                case SaveOutcome.Saved saved:
                    _document = edited;
                    _original = data;
                    OriginalText = edited.Text;
                    Prompt = null;
                    Message = saved.Backup is { } b ? $"Guardado · respaldo en {b}" : "Guardado";
                    if (Permissions == "") Permissions = (await files.Stat(FilePath))?.Permissions ?? "";
                    RaiseAll();
                    await ReloadBackups();
                    return true;
                case SaveOutcome.Conflict conflict:
                    AskConflict(conflict.Current);
                    return false;
                case SaveOutcome.DeletedOnServer:
                    Prompt = new InlinePrompt($"«{Name}» ya no existe en el servidor", "Alguien lo borró o lo movió mientras lo editabas.",
                    [
                        new("Cancelar", () => Prompt = null),
                        new("Crear de nuevo", () => _ = SaveNow(force: true, skipBackup: false), primary: true),
                    ]);
                    return false;
                default:
                    Prompt = new InlinePrompt("No se pudo crear el respaldo",
                        $"No hay permiso para escribir en la carpeta de «{Name}». Puedes guardar igual, pero sin copia anterior.",
                    [
                        new("Cancelar", () => Prompt = null),
                        new("Guardar sin respaldo", () => _ = SaveNow(force: false, skipBackup: true), primary: true),
                    ]);
                    return false;
            }
        }
        catch (TextEncodeException)
        {
            Message = "No se pudo guardar: el archivo es Latin-1 y el texto tiene caracteres que Latin-1 no admite";
        }
        catch (RemoteFilesException e) { Message = e.UserMessage("guardar", Name, Owner.Server.Name); }
        catch (Exception e) { Message = $"No se pudo guardar «{Name}»: {e.Message}"; }
        finally { IsSaving = false; }
        return false;
    }

    private void AskConflict(byte[] current)
    {
        Prompt = new InlinePrompt($"«{Name}» cambió en el servidor desde que lo abriste",
            "Tu texto sigue en el editor. Si sobrescribes, la versión del servidor queda en el respaldo.",
        [
            new("Cancelar", () => Prompt = null),
            new("Recargar y descartar mis cambios", () => AskReload(), danger: true),
            new("Ver diferencias", () =>
            {
                var server = TextDocument.Decode(current, Name).Document?.Text ?? "";
                Diff = new DiffViewModel("Servidor → lo que escribiste", LineDiff.Diff(server, _text));
            }),
            new("Sobrescribir de todas formas", () => _ = SaveNow(force: true, skipBackup: false), primary: true),
        ]);
    }

    private void AskReload() => Prompt = new InlinePrompt("¿Descartar lo que escribiste y cargar la versión del servidor?", null,
    [
        new("Cancelar", () => Prompt = null),
        new("Recargar y descartar", () => { Prompt = null; Diff = null; _ = Load(); }, danger: true),
    ]);

    [RelayCommand]
    private void Close()
    {
        if (!IsDirty || !IsEditing) { Owner.CloseEditor(); return; }
        Prompt = new InlinePrompt($"¿Guardar los cambios de «{Name}»?", null,
        [
            new("Cancelar", () => Prompt = null),
            new("Descartar", () => Owner.CloseEditor(), danger: true),
            new("Guardar", async () => { if (await SaveNow(false, false)) Owner.CloseEditor(); }, primary: true),
        ]);
    }

    [RelayCommand]
    private async Task Download()
    {
        var local = FilesTabViewModel.UniqueLocalPath(Name, Owner.DownloadsDir);
        try
        {
            await files.DownloadTo(FilePath, local);
            Message = $"Descargado: {System.IO.Path.GetFileName(local)}";
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{local}\"");
        }
        catch (Exception e) { Message = $"No se pudo descargar «{Name}»: {e.Message}"; }
    }

    [RelayCommand] private Task Retry() => Load();
    [RelayCommand] private void CloseDiff() => Diff = null;
    [RelayCommand] private void DismissMessage() => Message = null;
    [RelayCommand] private void ToggleBackups() => ShowBackups = !ShowBackups;

    /// <summary>Pone el contenido del respaldo en el editor, sin guardar.</summary>
    public async Task Restore(BackupRow backup)
    {
        if (await BackupText(backup) is not { } content) return;
        _text = content;
        TextReplaced?.Invoke(this, content);
        RaiseAll();
        Message = $"Restaurado desde {backup.Name} · sin guardar";
    }

    /// <summary>Diferencias del respaldo (antes) al texto del editor (después).</summary>
    public async Task Compare(BackupRow backup)
    {
        if (await BackupText(backup) is not { } content) return;
        Diff = new DiffViewModel($"{backup.Name} → editor", LineDiff.Diff(content, _text));
    }

    private async Task<string?> BackupText(BackupRow backup)
    {
        try
        {
            var data = await files.Download(RemotePath.Join(RemotePath.Parent(FilePath), backup.Name));
            if (TextDocument.Decode(data, Name).Document is { } doc) return doc.Text;
            Message = $"El respaldo {backup.Name} no es texto";
        }
        catch { Message = $"No se pudo leer {backup.Name}"; }
        return null;
    }

    private async Task ReloadBackups()
    {
        try
        {
            var list = await RemoteSave.Backups(FilePath, files);
            Backups.Clear();
            foreach (var b in list) Backups.Add(new BackupRow(this, b));
            OnPropertyChanged(nameof(HasBackups));
        }
        catch { /* se queda la lista anterior */ }
    }
}

public sealed class BackupRow(EditorViewModel editor, RemoteEntry entry)
{
    public string Name => entry.Name;
    public string Info => $"{FilesLook.Modified(entry.Modified)} · {FilesLook.Size(entry.Size)}";
    public IAsyncRelayCommand RestoreCommand { get; } = new AsyncRelayCommand(() => editor.Restore(new BackupRow(editor, entry)));
    public IAsyncRelayCommand CompareCommand { get; } = new AsyncRelayCommand(() => editor.Compare(new BackupRow(editor, entry)));
}

public sealed class DiffViewModel(string title, IReadOnlyList<LineDiff.Line> lines)
{
    public string Title { get; } = title;
    public IReadOnlyList<DiffLineRow> Lines { get; } = [.. lines.Select(l => new DiffLineRow(l))];
    public string Summary
    {
        get
        {
            var added = Lines.Count(l => l.Line.Change == LineDiff.Change.Added);
            var removed = Lines.Count(l => l.Line.Change == LineDiff.Change.Removed);
            return added + removed == 0 ? "Sin diferencias" : $"+{added} −{removed}";
        }
    }
}

public sealed class DiffLineRow(LineDiff.Line line)
{
    private static readonly IBrush AddedBg = new SolidColorBrush(Color.Parse("#1A3A26"));
    private static readonly IBrush RemovedBg = new SolidColorBrush(Color.Parse("#451216"));

    public LineDiff.Line Line { get; } = line;
    public string Text => (Line.Change switch { LineDiff.Change.Added => "+ ", LineDiff.Change.Removed => "− ", _ => "  " }) + Line.Text;
    public IBrush Background => Line.Change switch
    {
        LineDiff.Change.Added => AddedBg,
        LineDiff.Change.Removed => RemovedBg,
        _ => Avalonia.Media.Brushes.Transparent,
    };
}

/// <summary>Nombre del lenguaje para la barra de estado y su gramática TextMate (spec 6.3: detección por nombre).</summary>
public static class SyntaxNames
{
    /// <summary>(nombre visible, extensión que entiende TextMateSharp) o null = texto plano.</summary>
    public static (string Display, string? Extension) Detect(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (FileKinds.IsBackup(lower)) return ("Texto", null);
        if (lower == ".env" || lower.StartsWith(".env.")) return ("Variables (.env)", ".ini");
        if (lower.StartsWith("dockerfile")) return ("Dockerfile", ".dockerfile");
        if (lower is "nginx.conf" or "makefile") return lower == "makefile" ? ("Makefile", ".mk") : ("Config", ".ini");
        return FileKinds.Extension(lower) switch
        {
            "yml" or "yaml" => ("YAML", ".yaml"),
            "json" => ("JSON", ".json"),
            "xml" or "csproj" or "config" => ("XML", ".xml"),
            "html" or "htm" => ("HTML", ".html"),
            "css" => ("CSS", ".css"),
            "js" or "mjs" or "cjs" or "jsx" => ("JavaScript", ".js"),
            "ts" or "tsx" => ("TypeScript", ".ts"),
            "sh" or "bash" or "zsh" => ("Shell", ".sh"),
            "ps1" or "psm1" => ("PowerShell", ".ps1"),
            "py" => ("Python", ".py"),
            "php" => ("PHP", ".php"),
            "rb" => ("Ruby", ".rb"),
            "go" => ("Go", ".go"),
            "cs" => ("C#", ".cs"),
            "java" => ("Java", ".java"),
            "sql" => ("SQL", ".sql"),
            "md" or "markdown" => ("Markdown", ".md"),
            "ini" or "conf" or "cfg" or "properties" => ("Config", ".ini"),
            "toml" => ("TOML", ".ini"),
            "bat" or "cmd" => ("Batch", ".bat"),
            "lua" => ("Lua", ".lua"),
            "rs" => ("Rust", ".rs"),
            "c" or "h" or "cpp" => ("C/C++", ".cpp"),
            _ => ("Texto", null),
        };
    }

    public static string DisplayName(string fileName) => Detect(fileName).Display;
}
