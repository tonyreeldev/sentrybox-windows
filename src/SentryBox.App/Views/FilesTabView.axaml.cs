using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using SentryBox.App.ViewModels;
using TextMateSharp.Grammars;

namespace SentryBox.App.Views;

public partial class FilesTabView : UserControl
{
    private static RegistryOptions? _registry;
    private static readonly IBrush EditorBackground = new SolidColorBrush(Color.Parse("#101218"));

    public FilesTabView()
    {
        InitializeComponent();
        PathBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Vm is { } vm) { vm.GoToInputCommand.Execute(null); e.Handled = true; }
            if (e.Key == Key.Escape && Vm is { } v) { v.PathInput = v.Path; List.Focus(); e.Handled = true; }
        };
        List.KeyDown += OnListKey;
        List.AddHandler(DragDrop.DropEvent, OnDrop);
        List.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        KeyDown += OnKey;
    }

    private FilesTabViewModel? Vm => DataContext as FilesTabViewModel;
    private FilesTabViewModel? _wired;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_wired is not null) _wired.CopyRequested -= OnCopy;
        _wired = Vm;
        if (_wired is not null) _wired.CopyRequested += OnCopy;
    }

    private async void OnCopy(object? sender, string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    // ── Lista ──

    private static EntryRow? RowOf(object? sender) => (sender as Control)?.DataContext as EntryRow;

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (RowOf(sender) is { } row) _ = Vm?.Open(row);
    }

    private void OnRowAction(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _ = Vm?.Open(row);
    }

    private void OnMenuOpen(object? sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _ = Vm?.Open(r); }
    private void OnMenuDownload(object? sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _ = Vm?.Download(r); }
    private void OnMenuRename(object? sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) Vm?.RenameCommand.Execute(r); }
    private void OnMenuCopyPath(object? sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) Vm?.CopyPathCommand.Execute(r); }
    private void OnMenuDelete(object? sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) Vm?.DeleteCommand.Execute(r); }

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || vm.HasPrompt) return;
        var row = vm.SelectedRow;
        switch (e.Key)
        {
            case Key.Enter when row is not null: _ = vm.Open(row); break;
            case Key.Back: vm.UpCommand.Execute(null); break;
            case Key.Delete when row is not null: vm.DeleteCommand.Execute(row); break;
            case Key.F2 when row is not null: vm.RenameCommand.Execute(row); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.Editor is { } editor)
        {
            if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control) { editor.SaveCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                if (editor.HasPrompt) editor.Prompt = null;
                else if (editor.HasDiff) editor.Diff = null;
                else editor.CloseCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape && vm.HasPrompt) { vm.Prompt = null; e.Handled = true; }
        else if (e.Key == Key.F5) { vm.ReloadCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) { vm.BackCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.Alt) { vm.ForwardCommand.Execute(null); e.Handled = true; }
    }

    private void OnPromptInputAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not TextBox box) return;
        box.KeyDown += (_, k) =>
        {
            if (k.Key != Key.Enter || box.DataContext is not InlinePrompt p) return;
            p.Buttons.LastOrDefault(b => b.Primary)?.Command.Execute(null);
            k.Handled = true;
        };
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            // Al renombrar se elige el nombre sin la extensión, como el Explorador.
            var dot = box.Text?.LastIndexOf('.') ?? -1;
            box.SelectionStart = 0;
            box.SelectionEnd = dot > 0 ? dot : box.Text?.Length ?? 0;
        });
    }

    // ── Subir ──

    private async void OnUpload(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Subir a {vm.Path}",
            AllowMultiple = true,
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await vm.Upload(paths);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm || vm.HasEditor) return;
        var items = e.DataTransfer.TryGetFiles();
        var paths = items?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count > 0) await vm.Upload(paths);
    }

    // ── Editor ──

    private void OnEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not TextEditor editor || editor.Tag is not null) return;
        editor.Tag = "wired";
        EditorViewModel? bound = null;

        void Bind()
        {
            if (editor.DataContext is not EditorViewModel vm || vm == bound) return;
            if (bound is not null) bound.TextReplaced -= OnReplaced;
            bound = vm;
            vm.TextReplaced += OnReplaced;
            if (editor.Document.Text != vm.Text) editor.Document.Text = vm.Text;
            Configure(editor, vm);
        }

        void OnReplaced(object? s, string text)
        {
            editor.Document.Text = text;
            if (s is EditorViewModel vm) Configure(editor, vm);
        }

        editor.TextChanged += (_, _) => { if (bound is not null) bound.Text = editor.Document.Text; };
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (bound is not null) bound.Cursor = $"Línea {editor.TextArea.Caret.Line}, Col {editor.TextArea.Caret.Column}";
        };
        editor.DataContextChanged += (_, _) => Bind();
        Bind();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => editor.Focus());
    }

    private static void Configure(TextEditor editor, EditorViewModel vm)
    {
        editor.Options.IndentationSize = vm.IndentSize;
        editor.Options.ConvertTabsToSpaces = !vm.UsesTabs;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.Options.HighlightCurrentLine = true;

        var (_, ext) = SyntaxNames.Detect(vm.Name);
        if (editor.Tag is not TextMate.Installation installation)
        {
            _registry ??= new RegistryOptions(ThemeName.DarkPlus);
            installation = editor.InstallTextMate(_registry);
            editor.Tag = installation;
        }
        var language = ext is null ? null : _registry!.GetLanguageByExtension(ext);
        installation.SetGrammar(language is null ? null : _registry!.GetScopeByLanguageId(language.Id));
        // El tema de TextMate pone su propio fondo: se deja el de la terminal de SentryBox.
        editor.Background = EditorBackground;
    }
}
