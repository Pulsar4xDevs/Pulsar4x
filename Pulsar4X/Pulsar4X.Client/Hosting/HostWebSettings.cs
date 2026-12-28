using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>Where the browser UI listens, as the settings offer it: this computer only, every network, or an address typed in.</summary>
public enum HostWebBindChoice { Localhost = 0, AllInterfaces = 1, Custom = 2 }

/// <summary>The browser UI's fields as ImGui edits them (by ref). Shared by the launch settings and the console's restart.</summary>
public sealed class HostWebDraft
{
    public bool Enabled;
    public int Port = HostSettings.DefaultWebPort;
    public int BindChoice = (int)HostWebBindChoice.Localhost;
    public string CustomBind = "";
    public bool Newcomers;

    /// <summary>The address the choice stands for.</summary>
    public string Bind => (HostWebBindChoice)BindChoice switch
    {
        HostWebBindChoice.AllInterfaces => "0.0.0.0",
        HostWebBindChoice.Custom => (CustomBind ?? "").Trim(),
        _ => HostSettings.DefaultWebBind,
    };

    /// <summary>The draft for settings the server reports (the console's restart starts from what runs).</summary>
    public static HostWebDraft From(AdminWebSettings s) => new()
    {
        Enabled = true,
        Port = s.Port,
        BindChoice = (int)(s.Bind == HostSettings.DefaultWebBind ? HostWebBindChoice.Localhost
            : s.Bind == "0.0.0.0" ? HostWebBindChoice.AllInterfaces : HostWebBindChoice.Custom),
        CustomBind = s.Bind is HostSettings.DefaultWebBind or "0.0.0.0" ? "" : s.Bind,
        Newcomers = s.Newcomers,
    };

    /// <summary>The settings to send, keeping <paramref name="current"/>'s local join; null with the problem in <paramref name="error"/>.</summary>
    public AdminWebSettings? TryBuild(AdminWebSettings? current, out string? error)
    {
        error = HostSettings.ValidateWeb(Port, Bind);
        return error == null ? new AdminWebSettings(Port, Bind, Newcomers, current?.LocalJoin == true && IsLoopback(Bind)) : null;
    }

    private static bool IsLoopback(string bind) => IPAddress.TryParse(bind, out var a) && IPAddress.IsLoopback(a);
}

/// <summary>A browser UI address the console shows, with a Copy and an Open button.</summary>
public sealed record HostWebUrl(string Label, string Url);

/// <summary>What the console shows of the server's browser UI, built from its last <c>admin.webStatus</c>.</summary>
public sealed record HostWebView(
    AdminWebState State,
    string StateText,
    AdminWebSettings Settings,
    int? Port,
    string? Error,
    IReadOnlyList<HostWebUrl> Urls,
    IReadOnlyList<AdminWebSession> Browsers,
    IReadOnlyList<AdminLogLine> Log);

public static class HostWebUrls
{
    /// <summary>
    /// The addresses a browser opens: http://127.0.0.1:port/ for a loopback bind; that and each LAN address for 0.0.0.0; the bind
    /// address itself otherwise. Empty when nothing listens.
    /// </summary>
    public static IReadOnlyList<HostWebUrl> Describe(string bind, int? port, IReadOnlyList<IPAddress> lan)
    {
        var urls = new List<HostWebUrl>();
        if (port is not { } p || p <= 0) return urls;
        if (bind is "0.0.0.0" or "::" or "[::]")
        {
            urls.Add(new HostWebUrl("This computer", Url("127.0.0.1", p)));
            foreach (var address in lan) urls.Add(new HostWebUrl("LAN", Url(address.ToString(), p)));
        }
        else if (IPAddress.TryParse(bind, out var b) && IPAddress.IsLoopback(b))
            urls.Add(new HostWebUrl("This computer", Url(bind, p)));
        else
            urls.Add(new HostWebUrl("Network", Url(bind, p)));
        return urls;
    }

    public static string Url(string address, int port) => "http://" + HostTokens.FormatEndpoint(address, port) + "/";

    public static string DescribeState(AdminWebState state, int? port) => state switch
    {
        AdminWebState.Running => "Running" + (port is { } p ? " on port " + p.ToString(CultureInfo.InvariantCulture) : ""),
        AdminWebState.Starting => "Starting...",
        AdminWebState.Error => "Error: not listening",
        _ => "Stopped",
    };

    public static HostWebView ToView(AdminWebStatus s, IReadOnlyList<IPAddress> lan)
        => new(s.State, DescribeState(s.State, s.BoundPort), s.Settings, s.BoundPort, s.Error,
            s.State == AdminWebState.Running ? Describe(s.Settings.Bind, s.BoundPort, lan) : Array.Empty<HostWebUrl>(),
            s.Browsers ?? Array.Empty<AdminWebSession>(), s.Log ?? Array.Empty<AdminLogLine>());

    /// <summary>Opens <paramref name="url"/> in the system's browser. Only http(s) URLs; null when it opened, else why not
    /// (no browser, no desktop): it never throws.</summary>
    public static string? OpenInBrowser(string url, Func<ProcessStartInfo, Process?>? start = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return "Not a web address.";
        start ??= Process.Start;
        try
        {
            using var _ = start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException
                                     or System.IO.FileNotFoundException)
        {
            return "Could not open a browser: " + e.Message + " Copy the address instead.";
        }
    }
}
