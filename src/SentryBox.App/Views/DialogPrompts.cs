using Avalonia.Controls;
using Avalonia.Threading;
using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Views;

/// <summary>Las preguntas de la conexión SSH, como ventanas sobre la principal (desde cualquier hilo).</summary>
public sealed class DialogPrompts(Window owner) : ISshPrompts, IVncPrompts
{
    // Una pregunta a la vez aunque se abran varias terminales juntas.
    private readonly SemaphoreSlim _one = new(1, 1);

    public Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status) =>
        Ask(() => new HostKeyWindow(server, host, port, status).ShowDialog<bool>(owner));

    public Task<SecretAnswer?> AskSecret(SecretRequest request) =>
        Ask(() => new SecretWindow(request).ShowDialog<SecretAnswer?>(owner));

    public Task<bool> ConfirmVncHostKey(Server server, string address, string display, bool changed) =>
        Ask(() => new HostKeyWindow(server.Name, address, display, changed).ShowDialog<bool>(owner));

    public Task<VncCredentialsAnswer?> AskVncCredentials(Server server, bool userRequired, string initialUser, bool retry) =>
        Ask(() => new VncCredentialsWindow(server.Name, userRequired, initialUser, retry).ShowDialog<VncCredentialsAnswer?>(owner));

    private async Task<T> Ask<T>(Func<Task<T>> show)
    {
        await _one.WaitAsync();
        try { return await Dispatcher.UIThread.InvokeAsync(show); }
        finally { _one.Release(); }
    }
}
