namespace SentryBox.Core;

public static class SshPaths
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string SshDir => Path.Combine(Home, ".ssh");

    /// <summary>"~/x" o "~\x" → carpeta del usuario. Lo demás queda igual.</summary>
    public static string ExpandHome(string path) =>
        path == "~" ? Home
        : path.StartsWith("~/") || path.StartsWith(@"~\") ? Path.Combine(Home, path[2..].Replace('/', Path.DirectorySeparatorChar))
        : path;

    /// <summary>
    /// Ruta real de una clave. Acepta "~/.ssh/x" y, para listas copiadas de la Mac, rutas como
    /// "/Users/nombre/.ssh/x" o "/home/nombre/.ssh/x": si no existen tal cual, se busca el mismo nombre en ~/.ssh.
    /// </summary>
    public static string ResolveKeyPath(string path)
    {
        var expanded = ExpandHome(path);
        if (File.Exists(expanded)) return Path.GetFullPath(expanded);
        var unix = path.Replace('\\', '/');
        var marker = unix.IndexOf("/.ssh/", StringComparison.Ordinal);
        if ((unix.StartsWith("/Users/") || unix.StartsWith("/home/")) && marker >= 0)
        {
            var local = Path.Combine(SshDir, unix[(marker + "/.ssh/".Length)..].Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(local)) return local;
        }
        return expanded;
    }

    /// <summary>Dentro de la carpeta del usuario: "~/.ssh/x" (como lo escribe ssh). Fuera, la ruta tal cual.</summary>
    public static string Abbreviate(string path)
    {
        var full = Path.GetFullPath(path);
        var home = Home.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return full.StartsWith(home, StringComparison.OrdinalIgnoreCase)
            ? "~/" + full[home.Length..].Replace('\\', '/')
            : full;
    }

    /// <summary>Claves que ssh prueba por su cuenta si no se indica ninguna, en el mismo orden.</summary>
    public static IReadOnlyList<string> DefaultIdentities =>
        [.. new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(n => Path.Combine(SshDir, n)).Where(File.Exists)];
}
