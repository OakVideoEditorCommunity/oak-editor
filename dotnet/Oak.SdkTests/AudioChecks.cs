using Quercus;

internal static class AudioChecks
{
    /// <summary>Verify audio processing through the native session.</summary>
    public static void Run(string file)
    {
        using var session = EditorSession.Create();
        var footage = session.Import(file);
        var source = session.MixAsync(footage, 0, 4800).GetAwaiter().GetResult();
        var sequence = session.CreateSequence("Audio", 64, 32, new(30, 1));
        long before = EditHistory.Position;
        session.PlaceLinked(footage, 0, 30);
        if (EditHistory.Position != before + 1) throw new Exception("Split linked history");
        EditHistory.Undo();
        if (session.SequenceLength(sequence).Numerator != 0) throw new Exception("Linked undo");
        EditHistory.Redo();
        var mix = session.MixAsync(sequence, 0, 4800).GetAwaiter().GetResult();
        Console.WriteLine($"source={source.Max()} mix={mix.Max()}");
        if (source.Max() < 0.01f || mix.Max() < 0.01f) throw new Exception("Silent audio");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
        {
            using var output = new AudioOutput();
            var missing = Task.Run(() => AudioOutput.ResolveDevices("missing-oak-test", "missing-oak-test")).GetAwaiter().GetResult();
            if (missing != (-1, -1) || AudioOutput.ResolveDevices("", "") != missing)
                throw new Exception("Audio fallback");
            var names = AudioOutput.DeviceNames(true);
            if (names.Length != 0)
            {
                var resolved = AudioOutput.ResolveDevices(names[0], "");
                if (resolved != (0, -1)) throw new Exception("Audio device order");
                output.SelectDevices(resolved);
            }
            output.SelectDevices(missing);
            foreach (var pair in new[] { (-2, -1), (-1, -2) })
            {
                try { output.SelectDevices(pair); throw new Exception("Invalid audio index"); }
                catch (ArgumentOutOfRangeException) { }
            }
            try { using var duplicate = new AudioOutput(); throw new Exception("Two output owners"); }
            catch (InvalidOperationException) { }
            foreach (int size in new[] { 0, 1, 3 })
            {
                try { output.Push(new float[size]); throw new Exception("Partial stereo frame"); }
                catch (ArgumentException) { }
            }
            Exception? wrongThread = null;
            var worker = new Thread(() =>
            {
                try { output.Stop(); }
                catch (Exception error) { wrongThread = error; }
            });
            worker.Start();
            worker.Join();
            if (wrongThread is not InvalidOperationException) throw new Exception("Wrong output owner");
            output.Stop();
            output.Push(source);
            output.Push(mix);
            for (int i = 0; i < 200 && output.QueuedFrames > 0; i++) Thread.Sleep(10);
            Console.WriteLine($"clock={output.Seconds} queued={output.QueuedFrames}");
            if (output.Seconds < 0.19 || output.QueuedFrames != 0) throw new Exception("No device clock");
            output.Stop();
            if (output.QueuedFrames != 0 || output.Seconds >= 0) throw new Exception("Output did not stop");
            output.Dispose();
            try { _ = output.Seconds; throw new Exception("Disposed clock"); }
            catch (ObjectDisposedException) { }
        }
        EditHistory.Clear();
    }
}
