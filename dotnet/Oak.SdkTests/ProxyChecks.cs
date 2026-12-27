using Quercus;

internal static class ProxyChecks
{
    /// <summary>Exercise proxy generation and selection.</summary>
    public static void Run(string path, string blue)
    {
        var dir = Directory.CreateTempSubdirectory("oak-proxy-");
        try
        {
            using var session = EditorSession.Create();
            var source = session.Import(Path.GetFullPath(path));
            var seq = session.CreateSequence("Proxy", 64, 32, new(30, 1));
            session.SelectSequence(seq);
            session.PlaceLinked(source, 0, 29);
            if (session.Proxy(source).State != ProxyState.Missing) throw new Exception("Unexpected proxy");
            try { session.Proxy(seq); throw new Exception("Proxy on sequence"); } catch (ArgumentException) {}
            try { session.EnableProxy(source, true); throw new Exception("Missing proxy enabled"); } catch (InvalidOperationException) {}
            try { session.GenerateProxyAsync(source, dir.FullName, new(true)); throw new Exception("Pre-cancel"); }
            catch (OperationCanceledException) {}
            using var stop = new CancellationTokenSource();
            var pending = session.GenerateProxyAsync(source, dir.FullName, stop.Token);
            var audioClip = session.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0).Blocks[0].Id;
            // Check the clip audio chain independently of the video proxy.
            AudioChain Read() => session.AudioEffects(seq, audioClip);
            session.AppendAudio(Read(), "org.olivevideoeditor.Olive.volume");
            stop.Cancel();
            for (int i = 1; i <= 10; i++) session.SetAudioValue(Read(), 0, "volume_in", i / 10.0);
            if (Read().Effects.Single().Values["volume_in"] != 1) throw new Exception("Proxy and audio edit");
            session.RemoveAudio(Read(), 0);
            try { pending.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) {}
            if (session.Proxy(source).State == ProxyState.Generating) throw new Exception("Cancellation leaked job");
            if (session.Proxy(source).State != ProxyState.Ready)
                session.GenerateProxyAsync(source, dir.FullName).GetAwaiter().GetResult();
            var ready = session.Proxy(source);
            Console.WriteLine(ready);
            if (!ready.Enabled || ready.State != ProxyState.Ready || !File.Exists(ready.Path))
                throw new Exception("No playable proxy");
            try { session.GenerateProxyAsync(source, dir.FullName); throw new Exception("Overwrote ready proxy"); }
            catch (InvalidOperationException) {}
            var project = Path.Combine(dir.FullName, "proxy.ove");
            session.Save(project);
            using (var reopened = EditorSession.Open(project))
            {
                var restored = reopened.Proxy(reopened.MediaItems().Single().Id);
                if (!restored.Enabled || restored.State != ProxyState.Ready || restored.Path != ready.Path)
                    throw new Exception($"Proxy not restored {restored}");
            }
            // A contrasting fixture distinguishes actual proxy decoding from
            // successful metadata changes while still decoding the original.
            File.Copy(blue, ready.Path, true);
            // Compare proxy and original frame behavior.
            void CheckFrames(bool proxy, long frame)
            {
                foreach (var id in new[] { source, seq })
                {
                    var display = session.RenderAsync(id, new(frame, 30), 64, 32).GetAwaiter().GetResult();
                    var rgb = display.Pixels.Span.Slice(4 * (16 * 64 + 32), 3);
                    if (!(rgb[proxy ? 2 : 0] > rgb[proxy ? 0 : 2] + .06))
                        throw new Exception($"Proxy {proxy} viewer {id == source} {rgb[0]} {rgb[1]} {rgb[2]}");
                }
            }
            CheckFrames(true, 1);
            long history = EditHistory.Position;
            EditorSession.UseProxyMedia(false);
            try
            {
                CheckFrames(false, 1);
                if (!session.Proxy(source).Enabled || EditHistory.Position != history)
                    throw new Exception("Global preference modified footage");
            }
            finally { EditorSession.UseProxyMedia(true); }
            CheckFrames(true, 1);
            session.EnableProxy(source, false);
            CheckFrames(false, 1);
            if (session.Proxy(source).Enabled) throw new Exception("Disable");
            session.EnableProxy(source, true);
            if (!session.Proxy(source).Enabled) throw new Exception("Enable");
            CheckFrames(true, 1);
            File.Delete(ready.Path);
            CheckFrames(false, 2);
            string partial = ready.Path + ".working.mp4";
            File.WriteAllText(partial, "interrupted");
            using (var interrupted = EditorSession.Open(project))
            {
                var id = interrupted.MediaItems().Single().Id;
                if (interrupted.Proxy(id).State != ProxyState.Generating) throw new Exception("Missing stale state");
                var retry = interrupted.GenerateProxyAsync(id, Path.Combine(dir.FullName, "retry"));
                retry.GetAwaiter().GetResult();
                if (interrupted.Proxy(id).State != ProxyState.Ready ||
                    interrupted.Proxy(id).Path == ready.Path || File.ReadAllText(partial) != "interrupted")
                    throw new Exception("Interrupted proxy recovery");
                string retryPath = interrupted.Proxy(id).Path;
                try { interrupted.DeleteProxies([id], dir.FullName); throw new Exception("Wrong cache accepted"); }
                catch (InvalidOperationException) { }
                interrupted.DeleteProxies([id], Path.Combine(dir.FullName, "retry"));
                if (File.Exists(retryPath) || interrupted.Proxy(id).State != ProxyState.Missing || !File.Exists(path))
                    throw new Exception("Delete proxy");
            }
            Console.WriteLine("PROXY_OK");
        }
        finally { dir.Delete(true); }
    }
}
