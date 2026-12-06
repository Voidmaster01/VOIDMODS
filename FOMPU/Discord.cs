// Discord.cs - part of FOMPU: shows what FOMPU is doing on the player's Discord status ("Rich Presence").
//
// HOW DISCORD RICH PRESENCE WORKS
//   The Discord app on the PC listens on a local "named pipe" (a private pipe between two programs on one PC) called
//   discord-ipc-0 (or -1 ... -9). A program connects and sends "frames": 4 bytes saying what kind of message
//   (0 = hello, 1 = a command), 4 bytes saying how long it is, then JSON text. First a HELLO with the program's
//   Application ID, then a SET_ACTIVITY command with the text to show. Nothing goes to the internet from FOMPU for
//   this: only Discord itself talks to its servers.
//
// WHAT NEEDS SETTING UP
//   An Application ID (a public number, not a secret) from https://discord.com/developers/applications -> New
//   Application. Until one is set (DiscordClientId in MainForm.cs, or a "discord-id.txt" next to the settings),
//   this class does nothing at all.
//
// WHAT IT SHOWS
//   Only a general line like "Managing mods" and "3 mods installed". Never a folder path or an instance name (an
//   instance may be named after a person). The player can switch it off in the window.
//
// IT NEVER GETS IN THE WAY
//   Everything happens on its own background thread. If Discord isn't running, or closes, or answers badly, this class
//   just waits and tries again later; it never throws into the window and never blocks it.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Fompu
{
    internal sealed class Presence
    {
        private readonly string pipeBase;               // "discord-ipc-" (a test uses another name)
        private readonly Thread thread;
        private readonly object sync = new object();
        private volatile bool stop;
        // These fields are shared between the window's thread (Set) and this class's own thread (Loop). They are only
        // ever read or written inside lock (sync), and only briefly: the slow pipe work happens OUTSIDE the lock, so
        // the window never waits for Discord.
        private string clientId = "";
        private bool enabled;
        private string details = "", state = "";
        private bool dirty;                             // the text changed and still has to be sent
        private bool reconnect;                         // the Application ID or the switch changed: start over
        private long startedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private NamedPipeClientStream pipe;
        public string LastProblem = "";                 // for the log / tests; never shown as an error

        public Presence(string pipeBase)
        {
            this.pipeBase = pipeBase;
            thread = new Thread(Loop) { IsBackground = true };   // IsBackground: it never keeps the app open
            thread.Start();
        }

        // ids: the Application ID ("" = do nothing). on: the player's switch. details/state: the two lines of text.
        public void Set(string clientId, bool on, string details, string state)
        {
            lock (sync)
            {
                string id = clientId ?? "";
                bool want = on && id.Length > 0;
                if (id != this.clientId || want != enabled) reconnect = true;
                if (details != this.details || state != this.state) dirty = true;
                this.clientId = id; enabled = want; this.details = details ?? ""; this.state = state ?? "";
            }
        }

        // Called when the window closes: the loop removes the status, then ends (waits at most 2 s for that).
        public void Stop() { stop = true; thread.Join(2000); }

        // ---------------------------------------------------------------- the background loop
        private void Loop()
        {
            while (!stop)
            {
                bool on, send, restart;
                lock (sync) { on = enabled; send = dirty; restart = reconnect; dirty = false; reconnect = false; }
                try
                {
                    if (restart) { if (pipe != null) { TryClear(); } Drop(); }
                    if (!on) { if (pipe != null) { TryClear(); Drop(); } }
                    else if (pipe == null) { Connect(); }
                    else if (send) { SendActivity(); }
                }
                catch (Exception e) { LastProblem = e.Message; Drop(); }
                // Not connected: look again every 15 s (Discord may start later), but wake up early for a new setting.
                // Connected: check for changes twice a second.
                int wait = pipe == null && on ? 15000 : 400;
                while (wait > 0 && !stop) { Thread.Sleep(100); wait -= 100; lock (sync) { if (reconnect || dirty) break; } }
            }
            try { if (pipe != null) TryClear(); } catch { }
            Drop();
        }

        private void Drop() { try { if (pipe != null) pipe.Dispose(); } catch { } pipe = null; }

        // Tries discord-ipc-0 ... 9 (several Discord programs may run). Sends the HELLO and waits for the answer.
        private void Connect()
        {
            for (int n = 0; n < 10; n++)
            {
                var p = new NamedPipeClientStream(".", pipeBase + n, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { p.Connect(200); }
                catch { p.Dispose(); continue; }
                pipe = p;
                try
                {
                    Write(0, new Dictionary<string, object> { { "v", 1 }, { "client_id", clientId } });
                    Read();   // Discord answers with a READY frame
                    lock (sync) dirty = true;     // send the text right after connecting
                    LastProblem = "";
                    return;
                }
                catch (Exception e) { LastProblem = e.Message; Drop(); }
            }
        }

        private void SendActivity()
        {
            string d, s;
            lock (sync) { d = details; s = state; }
            var activity = new Dictionary<string, object>
            {
                { "details", d }, { "state", s },
                { "timestamps", new Dictionary<string, object> { { "start", startedAt } } }
            };
            Command(activity);
        }

        // Removes the status (when FOMPU is switched off or closes).
        private void TryClear() { try { if (pipe != null) Command(null); } catch { } }

        private void Command(object activity)
        {
            Write(1, new Dictionary<string, object>
            {
                { "cmd", "SET_ACTIVITY" }, { "nonce", Guid.NewGuid().ToString() },
                { "args", new Dictionary<string, object> { { "pid", System.Diagnostics.Process.GetCurrentProcess().Id }, { "activity", activity } } }
            });
            Read();   // every command gets an answer; reading it keeps the pipe tidy
        }

        // One frame out: kind (4 bytes), length (4 bytes), JSON.
        private void Write(int kind, Dictionary<string, object> body)
        {
            byte[] json = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
            var frame = new byte[8 + json.Length];
            BitConverter.GetBytes(kind).CopyTo(frame, 0);
            BitConverter.GetBytes(json.Length).CopyTo(frame, 4);
            json.CopyTo(frame, 8);
            pipe.Write(frame, 0, frame.Length);
            pipe.Flush();
        }

        // One frame in, with a 3 second limit so a silent Discord can't freeze this thread forever.
        private string Read()
        {
            byte[] header = ReadExactly(8);
            int length = BitConverter.ToInt32(header, 4);
            if (length < 0 || length > 1024 * 1024) throw new IOException("Discord sent a frame of a strange size.");
            return Encoding.UTF8.GetString(ReadExactly(length));
        }

        private byte[] ReadExactly(int count)
        {
            var buffer = new byte[count];
            int got = 0;
            while (got < count)
            {
                Task<int> t = pipe.ReadAsync(buffer, got, count - got);
                if (!t.Wait(3000)) throw new TimeoutException("Discord didn't answer.");
                if (t.Result <= 0) throw new EndOfStreamException("Discord closed the pipe.");
                got += t.Result;
            }
            return buffer;
        }
    }
}
