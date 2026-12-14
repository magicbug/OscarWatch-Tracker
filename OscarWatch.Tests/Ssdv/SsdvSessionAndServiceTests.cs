using System.Net;
using System.Net.Sockets;
using OscarWatch.Core.Ssdv;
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

    private static int FindFreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }
}
