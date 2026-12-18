using System.Diagnostics;
using System.Runtime.InteropServices;
using Msfs2024Ai.Copilot.Diagnostics;
using NAudio.CoreAudioApi;

namespace Msfs2024Ai.Copilot.Gsx;

// Couatl owns its audio session. Muting it leaves the GSX menus, notifications,
// brake instructions and tug telemetry available to the pushback controller.
internal sealed class GsxPushbackAudio : IDisposable
{
    private readonly Dictionary<string, AudioSessionControl> _mutedSessions = new();
    private DateTime _nextScan;
    private bool _reportedError;

    public void Mute(DateTime now)
    {
        if (now < _nextScan) return;
        _nextScan = now.AddSeconds(1);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var output in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (output)
                {
                    var sessions = output.AudioSessionManager.Sessions;
                    for (var index = 0; index < sessions.Count; index++)
                    {
                        var session = sessions[index];
                        var retained = false;
                        try
                        {
                            if (!IsCouatl(session.GetProcessID)) continue;
                            var key = output.ID + "/" + session.GetSessionInstanceIdentifier;
                            if (_mutedSessions.ContainsKey(key) || session.SimpleAudioVolume.Mute) continue;
                            session.SimpleAudioVolume.Mute = true;
                            _mutedSessions.Add(key, session);
                            retained = true;
                        }
                        finally
                        {
                            if (!retained) session.Dispose();
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (!_reportedError) AppLog.Write($"Could not mute GSX pushback audio: {ex.Message}");
            _reportedError = true;
        }
    }

    private static bool IsCouatl(uint processId)
    {
        if (processId == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("couatl64_MSFS2024", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var session in _mutedSessions.Values)
        {
            try
            {
                session.SimpleAudioVolume.Mute = false;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                AppLog.Write($"Could not restore a GSX audio session: {ex.Message}");
            }
            finally
            {
                session.Dispose();
            }
        }
        _mutedSessions.Clear();
        _nextScan = default;
        _reportedError = false;
    }
}
