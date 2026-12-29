using System.Security;

namespace Thalmesh.Agent.Host.Service;

/// <summary>The property list of a per-user LaunchAgent.</summary>
public static class LaunchAgentPlist
{
    /// <summary>
    /// The plist text: run at load, restarted whenever it exits (at most every 10 s), umask 077, output in the log
    /// folder. Every string is escaped; control characters are refused.
    /// </summary>
    public static string Render(LaunchdJob job)
    {
        if (job.Arguments.Append(job.LogDir).Any(a => a.Any(char.IsControl)))
        {
            throw new ServiceException("an argument holds a control character");
        }

        var arguments = string.Concat(job.Arguments.Select(a => $"\n    <string>{Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{Escape(job.Label)}</string>
              <key>ProgramArguments</key>
              <array>{arguments}
              </array>
              <key>RunAtLoad</key>
              <true/>
              <key>KeepAlive</key>
              <true/>
              <key>ThrottleInterval</key>
              <integer>10</integer>
              <key>Umask</key>
              <integer>63</integer>
              <key>StandardOutPath</key>
              <string>{Escape(Path.Combine(job.LogDir, job.Name + ".out.log"))}</string>
              <key>StandardErrorPath</key>
              <string>{Escape(Path.Combine(job.LogDir, job.Name + ".err.log"))}</string>
            </dict>
            </plist>

            """;
    }

    private static string Escape(string text) => SecurityElement.Escape(text)!;
}
