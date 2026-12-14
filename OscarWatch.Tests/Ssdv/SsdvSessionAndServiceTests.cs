using System.Net;
using System.Net.Sockets;
using OscarWatch.Core.Ssdv;
using OscarWatch.Recording;
using OscarWatch.Ssdv;

namespace OscarWatch.Tests.Ssdv;

public sealed class SsdvSessionAndServiceTests
{
    private static readonly byte[] ColorFecSsdv = Convert.FromBase64String(
        "VWYGEC0cKgAAAwIAAAAA5u1sfmxjnGf81tWln909ATjpVlbIxgFRhun4VtWNkDaq/fkjjvmrr4fS5GHxXvuPYxL20x5Xfbn+lWbS25X5eo9avajPa2Sq11KNwBPlj7x/AfTr0rDXxDdS3YitYVij5CM3zNx+nT6/WsYYGrOHuyt8v+HMpurWxPNFaOx0PnW1lD5lxKsa5wAep+g6nrXNnXt26Oxi6ZHmuP5D8uv5UrK7S7mdnLdWY5JP1PsKpNaAYZRhuh+la0cLTw95ylz+W3+Z1YvD0o8rm7tX9IRRC68fUYJzaLiKZKrtkgod3QRM00aGsnSyKGumSFODaFBtAlVmBhAtHCoAAQMCAAEAAz+5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/Q+I0O7xffwayA88WTKiAD60hGh79bTvcbjwjB3r63OWFS9BFVZgYQLRwqAAIDAgT////rsc2FVbF35lot2z8tPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtNFk7YjZJG7WOK8hjMh/ucHJXKzHiN9QTud/iqGpJc29hIGrL");

    [Fact]
    public void ProfileResolver_maps_all_satellite_database_ssdv_modes()
    {
        Assert.True(SsdvProfileResolver.IsSsdvModeType("SSDV 9k6 BPSK"));
        Assert.True(SsdvProfileResolver.IsSsdvModeType("9k6 GMSK Telemetry / SSDV"));
        Assert.False(SsdvProfileResolver.IsSsdvModeType("FM Repeater"));

        Assert.Equal(SsdvProfileId.Ao123Bpsk9600, SsdvProfileResolver.ResolveForModeType("SSDV 9k6 BPSK"));
        Assert.Equal(SsdvProfileId.Io86Il2p1200, SsdvProfileResolver.ResolveForModeType("SSDV 1k2 IL2P"));
        Assert.Equal(SsdvProfileId.GeoscanGfsk9600, SsdvProfileResolver.ResolveForModeType("SSDV 9k6 GFSK"));
        Assert.Equal(SsdvProfileId.HadesGmsk9600, SsdvProfileResolver.ResolveForModeType("9k6 GMSK Telemetry / SSDV"));
        Assert.Equal(SsdvProfileId.HadesFsk, SsdvProfileResolver.ResolveForModeType("SSDV"));
        Assert.True(SsdvProfileResolver.RequiresComplexIq(SsdvProfileId.Ao123Bpsk9600));
        Assert.False(SsdvProfileResolver.RequiresComplexIq(SsdvProfileId.Io86Il2p1200));
    }

    [Fact]
    public void SsdvPaths_and_PictureCatalog_round_trip_saved_image_and_packet_archive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var receivedUtc = new DateTime(2026, 12, 14, 9, 45, 12, DateTimeKind.Utc);
            var stem = SsdvPaths.PictureStem(receivedUtc, "AO-123", "G4DPZ", 0x2A);
            Assert.Equal("20261214_094512Z_AO-123_G4DPZ_img2A", stem);

            var jpgPath = SsdvPaths.UniqueFilePath(tempDir, stem, ".jpg");
            var ssdvPath = Path.ChangeExtension(jpgPath, ".ssdv");
            File.WriteAllBytes(jpgPath, [0xFF, 0xD8, 0xFF, 0xD9]);
            File.WriteAllBytes(ssdvPath, ColorFecSsdv);

            var catalog = SsdvPictureCatalog.Scan(tempDir);
            Assert.Single(catalog);
            var entry = catalog[0];
            Assert.Equal(jpgPath, entry.ImagePath);
            Assert.Equal(ssdvPath, entry.PacketArchivePath);
            Assert.Equal("AO-123", entry.Satellite);
            Assert.Equal("G4DPZ", entry.Callsign);
            Assert.Equal((byte)0x2A, entry.ImageId);
            Assert.Equal(receivedUtc, entry.ReceivedUtc);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task SsdvReceiverService_imports_file_and_receives_udp_packets_with_autosave()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-svc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = true,
                SaveRawPackets = true,
                UdpListenEnabled = true,
                UdpListenPort = FindFreeUdpPort()
            };

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(audio);
            receiver.SatelliteNameProvider = () => "IO-86";

            // 1) Offline file import -> decodes, auto-saves .jpg + .ssdv.
            var inputFile = Path.Combine(tempDir, "input.ssdv");
            File.WriteAllBytes(inputFile, ColorFecSsdv);

            SsdvSessionSnapshot? lastSnapshot = null;
            using var gotComplete = new ManualResetEventSlim(false);
            receiver.SessionUpdated += snap =>
            {
                lastSnapshot = snap;
                if (snap.Stats.HasEoi && snap.Stats.ReceivedPacketCount == 3)
                    gotComplete.Set();
            };

            var updatedCount = receiver.ImportPacketFile(inputFile, settings);
            Assert.Equal(1, updatedCount);
            Assert.NotNull(lastSnapshot);
            Assert.Equal("G4DPZ", lastSnapshot!.Key.Callsign);
            Assert.Equal(42, lastSnapshot.Key.ImageId);
            Assert.True(File.Exists(lastSnapshot.SavedImagePath));
            Assert.True(File.Exists(lastSnapshot.SavedPacketsPath));

            // 2) Clear and verify live UDP packet reception over loopback!
            receiver.ClearSessions();
            gotComplete.Reset();
            lastSnapshot = null;

            receiver.Start(settings, SsdvProfileId.PacketStreamOnly);
            // Wait briefly for UDP listener to bind.
            var bindDeadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < bindDeadline && !receiver.GetStatus().IsUdpListening)
                await Task.Delay(15);
            Assert.True(receiver.GetStatus().IsUdpListening);

            using (var sender = new UdpClient())
            {
                for (var i = 0; i < 3; i++)
                {
                    var packet = ColorFecSsdv[(i * 256)..((i + 1) * 256)];
                    await sender.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, settings.UdpListenPort));
                }
            }

            Assert.True(gotComplete.Wait(TimeSpan.FromSeconds(3)));
            Assert.NotNull(lastSnapshot);
            Assert.Equal(3, lastSnapshot!.Stats.ReceivedPacketCount);
            Assert.True(lastSnapshot.Stats.HasEoi);

            receiver.Stop();
            Assert.False(receiver.IsRunning);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void FrameAlignedAudioRing_preserves_stereo_iq_pair_alignment_during_overflow_and_odd_reads()
    {
        var ring = new FrameAlignedAudioRing();
        ring.Configure(capacityFrames: 4, channelCount: 2);

        // Write 6 stereo frames (overflows capacity of 4 -> drops oldest 2 whole frames cleanly).
        var input = new float[12];
        for (var f = 0; f < 6; f++)
        {
            input[2 * f] = f + 1;
            input[2 * f + 1] = -(f + 1);
        }

        var dropped = ring.Write(input);
        Assert.Equal(4, dropped); // 2 stereo frames = 4 floats dropped

        // Request an odd-length destination buffer (5 floats -> must return 4 floats = 2 whole pairs).
        var oddDest = new float[5];
        var read1 = ring.Read(oddDest);
        Assert.Equal(4, read1);
        Assert.Equal(3f, oddDest[0]);
        Assert.Equal(-3f, oddDest[1]);
        Assert.Equal(4f, oddDest[2]);
        Assert.Equal(-4f, oddDest[3]);

        var rest = new float[8];
        var read2 = ring.Read(rest);
        Assert.Equal(4, read2);
        Assert.Equal(5f, rest[0]);
        Assert.Equal(-5f, rest[1]);
        Assert.Equal(6f, rest[2]);
        Assert.Equal(-6f, rest[3]);
    }

    [Fact]
    public void SsdvReceiverService_honors_save_raw_packets_toggle_and_flushes_throttled_updates_on_stop()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"oscarwatch-ssdv-toggle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var audio = new SsdvAudioService();
            using var service = new SsdvReceiverService(audio);

            var snapshots = new List<SsdvSessionSnapshot>();
            service.SessionUpdated += s => snapshots.Add(s);

            // Ingest two non-EOI packets back-to-back within the 200 ms preview throttle window.
            var settingsNoArchive = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = false,
                SaveRawPackets = false
            };

            service.IngestPacketBytes(ColorFecSsdv.AsSpan(0, 256), settingsNoArchive, forceEmit: false);
            service.IngestPacketBytes(ColorFecSsdv.AsSpan(256, 256), settingsNoArchive, forceEmit: false);

            // First packet emitted immediately; second packet was throttled, and Stop() must flush it!
            Assert.Single(snapshots);
            Assert.Equal(1, snapshots[0].Stats.ReceivedPacketCount);

            service.Stop();
            Assert.Equal(2, snapshots.Count);
            Assert.Equal(2, snapshots[1].Stats.ReceivedPacketCount);

            var key = snapshots[0].Key;

            // Save with SaveRawPackets = false -> JPEG only, no .ssdv file.
            var saved1 = service.SaveSessionToFolder(key, settingsNoArchive);
            Assert.NotNull(saved1);
            Assert.NotNull(saved1!.SavedImagePath);
            Assert.Null(saved1.SavedPacketsPath);
            var expectedArchive = Path.ChangeExtension(saved1.SavedImagePath!, ".ssdv");
            Assert.False(File.Exists(expectedArchive));

            // Enable SaveRawPackets = true and save again -> creates the .ssdv archive!
            var settingsWithArchive = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = false,
                SaveRawPackets = true
            };
            var saved2 = service.SaveSessionToFolder(key, settingsWithArchive);
            Assert.NotNull(saved2);
            Assert.Equal(saved1.SavedImagePath, saved2!.SavedImagePath);
            Assert.Equal(expectedArchive, saved2.SavedPacketsPath);
            Assert.True(File.Exists(expectedArchive));
            Assert.Equal(512, new FileInfo(expectedArchive).Length);

            // Disable SaveRawPackets again -> no longer reports or rewrites archive.
            var saved3 = service.SaveSessionToFolder(key, settingsNoArchive);
            Assert.NotNull(saved3);
            Assert.Null(saved3!.SavedPacketsPath);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SsdvSessionManager_separates_reused_image_id_generations_while_merging_retransmissions()
    {
        var manager = new SsdvSessionManager();
        Assert.True(SsdvPacketParser.TryParsePacket(ColorFecSsdv.AsSpan(0, 256), out var pkt0));
        Assert.True(SsdvPacketParser.TryParsePacket(ColorFecSsdv.AsSpan(256, 256), out var pkt1));

        var key0 = manager.IngestPacket(pkt0!);
        Assert.NotNull(key0);
        Assert.Equal(0, key0!.Value.Generation);

        // Genuine retransmission of identical packet 0 merges without creating a new generation.
        Assert.Null(manager.IngestPacket(pkt0!));
        Assert.Equal(key0, manager.IngestPacket(pkt1!));
        Assert.Single(manager.Sessions);

        // Build a different valid SSDV packet reusing the exact same callsign + 8-bit ImageId + PacketId=0.
        var newImgRaw = ColorFecSsdv[..256].ToArray();
        newImgRaw[20] ^= 0x5A; // distinct JPEG payload
        var crc = SsdvCrc32.Compute(newImgRaw.AsSpan(1, 219));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(newImgRaw.AsSpan(220, 4), crc);
        OscarWatch.Core.Ssdv.Fec.CcsdsReedSolomon255.Encode(newImgRaw.AsSpan(1, 223), newImgRaw.AsSpan(224, 32));
        Assert.True(SsdvPacketParser.TryParsePacket(newImgRaw, out var newImgPkt0));

        var keyGen1 = manager.IngestPacket(newImgPkt0!);
        Assert.NotNull(keyGen1);
        Assert.Equal(key0.Value.Callsign, keyGen1!.Value.Callsign);
        Assert.Equal(key0.Value.ImageId, keyGen1.Value.ImageId);
        Assert.Equal(1, keyGen1.Value.Generation);
        Assert.Equal(2, manager.Sessions.Count);

        // Retransmitting either packet 0 OR packet 1 from generation 0 must deduplicate against
        // generation 0 rather than leaking packet 1 into generation 1's empty slot or spawning generation 2!
        Assert.Null(manager.IngestPacket(pkt0!));
        Assert.Null(manager.IngestPacket(pkt1!));
        Assert.Equal(2, manager.Sessions.Count);
        Assert.True(manager.TryGetSession(keyGen1.Value, out var gen1Session));
        Assert.Equal(1, gen1Session!.SystematicPacketCount);

        // Same payload/MCU fields as pkt0 but changed quality metadata must open a new generation (2),
        // not match HasIdenticalPacket against generation 0!
        var diffMetaRaw = ColorFecSsdv[..256].ToArray();
        diffMetaRaw[11] ^= 0x08; // toggle one quality bit
        var crcMeta = SsdvCrc32.Compute(diffMetaRaw.AsSpan(1, 219));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(diffMetaRaw.AsSpan(220, 4), crcMeta);
        OscarWatch.Core.Ssdv.Fec.CcsdsReedSolomon255.Encode(diffMetaRaw.AsSpan(1, 223), diffMetaRaw.AsSpan(224, 32));
        Assert.True(SsdvPacketParser.TryParsePacket(diffMetaRaw, out var diffMetaPkt0));

        var keyGen2 = manager.IngestPacket(diffMetaPkt0!);
        Assert.NotNull(keyGen2);
        Assert.Equal(2, keyGen2!.Value.Generation);
        Assert.Equal(3, manager.Sessions.Count);
    }

    [Fact]
    public void SsdvPictureCatalog_round_trips_16bit_geoscan_image_ids()
    {
        var utc = new DateTime(2026, 12, 14, 13, 0, 0, DateTimeKind.Utc);
        var stem = SsdvPaths.PictureStem(utc, "Geoscan-2", "GEOSCAN-2", 263);
        Assert.EndsWith("_img0107", stem, StringComparison.Ordinal);

        var described = SsdvPictureCatalog.Describe(Path.Combine("/tmp", stem + ".jpg"), utc, 12345);
        Assert.Equal("Geoscan-2", described.Satellite);
        Assert.Equal("GEOSCAN-2", described.Callsign);
        Assert.Equal(263, described.ImageId);
    }

    [Fact]
    public async Task SsdvReceiverService_autosave_failure_keeps_udp_loop_alive_and_publishes_unsaved_preview()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-autosave-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var shouldFailWrites = true;
            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = true,
                SaveRawPackets = true,
                UdpListenEnabled = true,
                UdpListenPort = FindFreeUdpPort()
            };

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(
                audio,
                fileWriter: (path, bytes) =>
                {
                    if (Volatile.Read(ref shouldFailWrites))
                        throw new IOException("Simulated disk full");
                    File.WriteAllBytes(path, bytes);
                });

            SsdvSessionSnapshot? firstSnapshot = null;
            SsdvSessionSnapshot? completeSnapshot = null;
            using var gotFirst = new ManualResetEventSlim(false);
            using var gotComplete = new ManualResetEventSlim(false);
            receiver.SessionUpdated += snap =>
            {
                firstSnapshot ??= snap;
                gotFirst.Set();
                if (snap.Stats.HasEoi && snap.Stats.ReceivedPacketCount == 3)
                {
                    completeSnapshot = snap;
                    gotComplete.Set();
                }
            };

            receiver.Start(settings, SsdvProfileId.PacketStreamOnly);
            var bindDeadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < bindDeadline && !receiver.GetStatus().IsUdpListening)
                await Task.Delay(15);

            var status = receiver.GetStatus();
            Assert.True(status.IsRunning);
            Assert.True(status.IsUdpListening);

            using var sender = new UdpClient();
            var ep = new IPEndPoint(IPAddress.Loopback, status.UdpPort);

            // Send packet 0 while disk writes fail — autosave fails, unsaved preview still publishes,
            // and the UDP listener remains alive for packets 1 and 2.
            await sender.SendAsync(ColorFecSsdv[..256], 256, ep);
            Assert.True(gotFirst.Wait(TimeSpan.FromSeconds(5)), "Unsaved preview was not published after autosave failure.");
            Assert.NotNull(firstSnapshot);
            Assert.Null(firstSnapshot!.SavedImagePath);
            Assert.Contains("Simulated disk full", receiver.GetStatus().LastError, StringComparison.Ordinal);
            Assert.True(receiver.GetStatus().IsUdpListening);

            await sender.SendAsync(ColorFecSsdv[256..512], 256, ep);
            await sender.SendAsync(ColorFecSsdv[512..768], 256, ep);
            Assert.True(gotComplete.Wait(TimeSpan.FromSeconds(5)), "UDP loop did not survive autosave failure.");
            Assert.NotNull(completeSnapshot);
            Assert.True(completeSnapshot!.Stats.HasEoi);
            Assert.Equal(3, completeSnapshot.Stats.ReceivedPacketCount);
            Assert.Null(completeSnapshot.SavedImagePath);
            Assert.True(completeSnapshot.JpegBytes.Length > 500);
            Assert.True(receiver.GetStatus().IsUdpListening);

            // Explicit manual SaveSessionToFolder must still surface the I/O exception.
            Assert.Throws<IOException>(() => receiver.SaveSessionToFolder(completeSnapshot.Key, settings));

            // Once the disk recovers, manual SaveSessionToFolder succeeds without stale path reservations.
            Volatile.Write(ref shouldFailWrites, false);
            var saved = receiver.SaveSessionToFolder(completeSnapshot.Key, settings);
            Assert.NotNull(saved);
            Assert.NotNull(saved!.SavedImagePath);
            Assert.True(File.Exists(saved.SavedImagePath));
            Assert.NotNull(saved.SavedPacketsPath);
            Assert.True(File.Exists(saved.SavedPacketsPath));

            receiver.Stop();
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SsdvReceiverService_raw_jpeg_autosave_failure_continues_and_publishes_unsaved_preview()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-raw-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var wavPath = Path.Combine(tempDir, "stub.wav");
            WriteMinimalMonoWav(wavPath, 8000, new short[800]);

            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = true
            };

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(
                audio,
                pipelineFactory: _ => new StubRawJpegPipeline(),
                fileWriter: (_, _) => throw new IOException("Simulated raw disk full"));

            var snapshots = new List<SsdvSessionSnapshot>();
            receiver.SessionUpdated += snap => snapshots.Add(snap);

            var count = receiver.DecodeWavFile(wavPath, SsdvProfileId.GeoscanGfsk9600, settings);
            Assert.Equal(2, count);
            Assert.NotEmpty(snapshots);
            var last = snapshots[^1];
            Assert.True(last.Stats.HasEoi);
            Assert.Null(last.SavedImagePath);
            Assert.Equal([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02, 0xFF, 0xD9], last.JpegBytes);
            Assert.Contains("Simulated raw disk full", receiver.GetStatus().LastError, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class StubRawJpegPipeline : ISsdvAudioPipeline
    {
        private bool _emitted;

        public SsdvProfileId Profile => SsdvProfileId.GeoscanGfsk9600;
        public bool RequiresComplexIq => false;
        public bool IsLocked => true;
        public double CarrierOffsetHz => 0;

        public void Reset() => _emitted = false;

        public void ProcessMono(
            ReadOnlySpan<float> samples,
            int sampleRate,
            Action<SsdvPacket> onPacket,
            Action<SsdvRawJpegFrame>? onRawJpeg = null)
        {
            if (_emitted || onRawJpeg is null)
                return;
            _emitted = true;
            onRawJpeg(new SsdvRawJpegFrame("GEOSCAN-2", 7, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02], HasEoi: false));
            onRawJpeg(new SsdvRawJpegFrame("GEOSCAN-2", 7, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02, 0xFF, 0xD9], HasEoi: true));
        }

        public void ProcessComplexIq(
            ReadOnlySpan<float> interleavedIq,
            int sampleRate,
            Action<SsdvPacket> onPacket,
            Action<SsdvRawJpegFrame>? onRawJpeg = null)
        {
        }
    }

    private static void WriteMinimalMonoWav(string path, int sampleRate, short[] samples)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        var dataBytes = samples.Length * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (var s in samples)
            bw.Write(s);
    }

    [Fact]
    public async Task SsdvReceiverService_stop_async_waits_for_slow_autosave_so_immediate_restart_rebinds_udp_port()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-slow-stop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var writeStarted = new ManualResetEventSlim(false);
            var releaseSlowWrite = new ManualResetEventSlim(false);
            var slowOnce = 1;

            var port = FindFreeUdpPort();
            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = true,
                SaveRawPackets = false,
                UdpListenEnabled = true,
                UdpListenPort = port
            };

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(
                audio,
                fileWriter: (path, bytes) =>
                {
                    if (Interlocked.Exchange(ref slowOnce, 0) == 1)
                    {
                        writeStarted.Set();
                        releaseSlowWrite.Wait(TimeSpan.FromSeconds(5));
                    }

                    File.WriteAllBytes(path, bytes);
                });

            await receiver.StartAsync(settings, SsdvProfileId.PacketStreamOnly);
            var bindDeadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < bindDeadline && !receiver.GetStatus().IsUdpListening)
                await Task.Delay(15);
            Assert.True(receiver.GetStatus().IsUdpListening);

            using var sender = new UdpClient();
            var ep = new IPEndPoint(IPAddress.Loopback, port);
            await sender.SendAsync(ColorFecSsdv[..256], 256, ep);
            Assert.True(writeStarted.Wait(TimeSpan.FromSeconds(5)));

            // Begin StopAsync while the UDP worker is blocked in a >1 s autosave write.
            var stopTask = receiver.StopAsync();
            await Task.Delay(1200);
            Assert.False(stopTask.IsCompleted, "StopAsync must wait for the in-flight autosave worker to release the UDP socket.");

            releaseSlowWrite.Set();
            await stopTask;

            // Immediate restart on the same UDP port must succeed cleanly without port conflicts or stale status.
            await receiver.StartAsync(settings, SsdvProfileId.PacketStreamOnly);
            var rebindDeadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < rebindDeadline && !receiver.GetStatus().IsUdpListening)
                await Task.Delay(15);

            var status = receiver.GetStatus();
            Assert.True(status.IsRunning);
            Assert.True(status.IsUdpListening);
            Assert.Null(status.LastError);

            await receiver.StopAsync();
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task SsdvReceiverService_concurrent_publishers_assign_monotonic_revisions_and_clear_drains_inflight_save()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ow-ssdv-rev-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var saveEntered = new ManualResetEventSlim(false);
            var allowSaveFinish = new ManualResetEventSlim(false);
            var blockFirstSave = 1;

            var settings = new SsdvSettings
            {
                OutputFolder = tempDir,
                AutoSaveImages = false,
                SaveRawPackets = false
            };

            using var audio = new SsdvAudioService();
            using var receiver = new SsdvReceiverService(
                audio,
                fileWriter: (path, bytes) =>
                {
                    if (Interlocked.Exchange(ref blockFirstSave, 0) == 1)
                    {
                        saveEntered.Set();
                        allowSaveFinish.Wait(TimeSpan.FromSeconds(5));
                    }

                    File.WriteAllBytes(path, bytes);
                });

            var events = new List<(long Revision, int PacketCount, long EpochAtCallback)>();
            long uiEpoch = 0;
            receiver.SessionUpdated += snap =>
            {
                lock (events)
                    events.Add((snap.Revision, snap.Stats.ReceivedPacketCount, Volatile.Read(ref uiEpoch)));
            };

            // Packet 0 ingested -> revision 1.
            Assert.Equal(1, receiver.IngestPacketBytes(ColorFecSsdv[..256], settings, forceEmit: true));
            var key = new SsdvImageKey("G4DPZ", 42);

            // Start a slow manual save capturing packet 0 only (revision 2).
            var slowSaveTask = Task.Run(() => receiver.SaveSessionToFolder(key, settings));
            Assert.True(saveEntered.Wait(TimeSpan.FromSeconds(5)));

            // While slow save is blocked on disk, ingest packet 1 and packet 2 (higher revisions!).
            Assert.Equal(1, receiver.IngestPacketBytes(ColorFecSsdv[256..768], settings, forceEmit: true));

            // Now start ClearSessions on another thread while slowSaveTask still holds _clearGate.ReadLock.
            var clearTask = Task.Run(() => receiver.ClearSessions(() => Interlocked.Increment(ref uiEpoch)));
            await Task.Delay(50);

            // Release slowSaveTask: its snapshot (packetCount=1, revision=2) publishes BEFORE ClearSessions
            // acquires the write lock and increments uiEpoch, so its callback sees epoch 0 (< post-clear epoch 1).
            allowSaveFinish.Set();
            await slowSaveTask;
            await clearTask;

            Assert.Equal(1, Volatile.Read(ref uiEpoch));
            lock (events)
            {
                Assert.True(events.Count >= 3);
                // Every pre-clear callback was stamped with epoch 0 (so the UI epoch check drops all of them!).
                Assert.All(events, e => Assert.Equal(0, e.EpochAtCallback));

                // The newer 3-packet snapshot has a strictly higher revision than the delayed 1-packet save,
                // even though the 1-packet save published last.
                var threePktRev = events.First(e => e.PacketCount == 3).Revision;
                var delayedOnePktRev = events[^1].Revision;
                Assert.Equal(1, events[^1].PacketCount);
                Assert.True(threePktRev > delayedOnePktRev, $"Expected 3-packet rev ({threePktRev}) > delayed 1-packet rev ({delayedOnePktRev}).");
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Theory]
    [InlineData(1, 16, 1)]
    [InlineData(2, 16, 1)]
    [InlineData(1, 24, 1)]
    [InlineData(2, 24, 1)]
    [InlineData(1, 32, 3)]
    [InlineData(2, 32, 3)]
    public void SsdvWavReader_Stream_matches_Read_across_formats_and_preserves_frame_alignment(
        int channels,
        int bitsPerSample,
        ushort audioFormat)
    {
        const int sampleRate = 48000;
        const int totalFrames = 100; // intentionally not a multiple of block size 17
        var expected = new float[totalFrames * channels];
        for (var i = 0; i < expected.Length; i++)
            expected[i] = (float)Math.Sin(i * 0.13) * 0.75f;

        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            var bytesPerSample = bitsPerSample / 8;
            var dataBytes = totalFrames * channels * bytesPerSample;
            bw.Write("RIFF"u8);
            bw.Write(36 + dataBytes);
            bw.Write("WAVE"u8);
            bw.Write("fmt "u8);
            bw.Write(16);
            bw.Write(audioFormat);
            bw.Write((ushort)channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * bytesPerSample);
            bw.Write((ushort)(channels * bytesPerSample));
            bw.Write((ushort)bitsPerSample);
            bw.Write("data"u8);
            bw.Write(dataBytes);
            foreach (var s in expected)
            {
                if (audioFormat == 1 && bitsPerSample == 16)
                {
                    bw.Write((short)Math.Clamp((int)Math.Round(s * 32767f), -32768, 32767));
                }
                else if (audioFormat == 1 && bitsPerSample == 24)
                {
                    var v = Math.Clamp((int)Math.Round(s * 8388607f), -8388608, 8388607);
                    bw.Write((byte)(v & 0xFF));
                    bw.Write((byte)((v >> 8) & 0xFF));
                    bw.Write((byte)((v >> 16) & 0xFF));
                }
                else
                {
                    bw.Write(s);
                }
            }
        }

        ms.Position = 0;
        var fullRead = SsdvWavReader.Read(ms);

        ms.Position = 0;
        var streamed = new List<float>();
        var blockCount = 0;
        var fmt = SsdvWavReader.Stream(ms, (f, block) =>
        {
            blockCount++;
            Assert.Equal(0, block.Length % channels); // always frame-aligned (never splits an I/Q pair)
            streamed.AddRange(block.ToArray());
        }, maxFramesPerBlock: 17);

        Assert.Equal(sampleRate, fmt.SampleRate);
        Assert.Equal(channels, fmt.Channels);
        Assert.Equal(totalFrames, fmt.TotalFrames);
        Assert.True(blockCount > 1);
        Assert.Equal(fullRead.Samples, streamed.ToArray());
    }

    private static int FindFreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }
}
