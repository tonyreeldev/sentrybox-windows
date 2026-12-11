using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>Ctrl+K: buscar un servidor y saltar a él (Intro) o conectarse (Ctrl+Intro).</summary>
public sealed partial class QuickSwitcherViewModel : ObservableObject
{
    private readonly IReadOnlyList<Server> _servers;
    private readonly Func<Server, ServerStatus> _status;
    private readonly Action<Server, bool> _go;

    public QuickSwitcherViewModel(IReadOnlyList<Server> servers, Func<Server, ServerStatus> status, Action<Server, bool> go)
    {
        _servers = servers;
        _status = status;
        _go = go;
        Refresh();
    }

    public ObservableCollection<ServerItemViewModel> Results { get; } = [];

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial ServerItemViewModel? Current { get; set; }

    public bool IsEmpty => Results.Count == 0;
    public string EmptyText => _servers.Count == 0 ? "Todavía no hay servidores." : "Ningún servidor coincide.";

    /// <summary>La ventana se cierra cuando se eligió algo.</summary>
    public event EventHandler? Done;

    partial void OnQueryChanged(string value) => Refresh();

    private void Refresh()
    {
        Results.Clear();
        foreach (var s in QuickSwitcher.Rank(_servers, Query)) Results.Add(new ServerItemViewModel(s, _status(s)));
        Current = Results.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        var index = Current is null ? -1 : Results.IndexOf(Current);
        Current = Results[((index + delta) % Results.Count + Results.Count) % Results.Count];
    }

    /// <param name="connect">Conectar (SSH, o VNC, o RDP) en vez de solo ir al servidor.</param>
    public void Go(bool connect, ServerItemViewModel? item = null)
    {
        if ((item ?? Current) is not { } chosen) return;
        Done?.Invoke(this, EventArgs.Empty);
        _go(chosen.Server, connect);
    }
}
