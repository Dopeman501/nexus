using System;

namespace Nexus.Overlay;

/// <summary>One display-off command for the interactive Y70 kiosk, on its window thread.</summary>
internal sealed class PanelMonitorPower(string kioskUrl)
{
    private const uint WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;
    private const int DisplayOff = 2;
    private const int MinimumIntervalMs = 1000;
    private long? _lastRequest;
    internal const uint SettleMs = 400;
    private Pending? _pending;
    private Pending? _watch;
    private long _postedAt;
    private bool _sawOff;

    internal readonly record struct Pending(string Source, int Id, long Started, uint? InputTick, bool Recovery = false)
    {
        public bool CanPost(long now, uint? inputTick) =>
            now - Started is >= SettleMs and <= 1000 && InputTick == inputTick;
    }

    internal bool TryArm(string? source, int id, long now, uint? inputTick)
    {
        if (_pending.HasValue || source is null || !IsLiveDevicePage(source) || id <= 0) return false;
        _watch = null;
        _pending = new Pending(source, id, now, inputTick);
        return true;
    }

    internal Pending? TakeDue(long now)
    {
        if (_pending is not { } request || now - request.Started < SettleMs) return null;
        _pending = null;
        return request;
    }

    internal bool Cancel(string? source, int id)
    {
        if ((_pending ?? _watch) is not { } request || request.Id != id || request.Source != source) return false;
        Clear();
        return true;
    }

    internal void Clear()
    {
        _pending = null;
        _watch = null;
    }

    // Only a confirmed off-to-on transition without new input qualifies.
    // A missing notification, a normal wake or a second bounce ends the attempt.
    internal void WatchWake(Pending request, long now)
    {
        _watch = request.Recovery || request.InputTick is null ? null : request;
        _postedAt = now;
        _sawOff = false;
    }

    internal bool ObserveDisplay(int state, long now, uint? tick)
    {
        if (_watch is not { } request) return false;
        if (now - _postedAt is < 0 or > 1000 || tick != request.InputTick)
        {
            _watch = null;
            return false;
        }
        if (state == 0)
        {
            _sawOff = true;
            return false;
        }
        if (state != 1 || !_sawOff) return false;
        _watch = null;
        _pending = request with { Started = now, Recovery = true };
        return true;
    }

    internal bool TryPost(string? source, long now, Func<uint, IntPtr, IntPtr, bool> post, bool recovery = false)
    {
        if (!IsLiveDevicePage(source)) return false;
        if (!recovery && _lastRequest is long last && now - last < MinimumIntervalMs) return false;
        _lastRequest = now;
        // The kiosk's default window procedure handles SC_MONITORPOWER for the desktop.
        return post(WmSysCommand, (IntPtr)ScMonitorPower, (IntPtr)DisplayOff);
    }

    private bool IsLiveDevicePage(string? source)
    {
        // PanelEntrypoint replaces the boot URL with /panel/<deviceId> and retains displayHz.
        if (!WebViewWidgetProtocol.IsPanelOrigin(source, kioskUrl)
            || !Uri.TryCreate(source, UriKind.Absolute, out var page)
            || !page.IsLoopback || !page.AbsolutePath.StartsWith("/panel/", StringComparison.Ordinal))
            return false;
        var id = page.AbsolutePath["/panel/".Length..];
        return id.Length > 0 && id != "phone" && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && (page.Query.Length == 0 || page.Query.StartsWith("?displayHz=", StringComparison.Ordinal)
                && int.TryParse(page.Query["?displayHz=".Length..], out _));
    }

    internal static string Result(int requestId, bool accepted) =>
        FormattableString.Invariant($$"""{"type":"nexus.panel.monitorsOffResult","requestId":{{requestId}},"accepted":{{(accepted ? "true" : "false")}}}""");
}
