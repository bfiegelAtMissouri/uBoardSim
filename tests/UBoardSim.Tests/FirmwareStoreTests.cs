// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

public class FirmwareStoreTests
{
    /// <summary>Answers every request with one body, counting the requests.</summary>
    sealed class OneFileHandler(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            ++Requests;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    static byte[] TarGz(string name, byte[] data)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
        return output.ToArray();
    }

    static string NewFolder() => Path.Combine(Path.GetTempPath(), "uboardsim-store-" + Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "Firmware store: a file is taken from its .tar.gz archive, checked, cached, and then read without the network")]
    public async Task DownloadsChecksAndCaches()
    {
        byte[] rom = [1, 2, 3, 4, 5];
        var file = new FirmwareFile("rom.elf", "a test ROM", new Uri("https://example.com/roms.tar.gz"), "rom.elf",
            Convert.ToHexString(SHA256.HashData(rom)));
        var handler = new OneFileHandler(TarGz("roms/rom.elf", rom));
        using var client = new HttpClient(handler);
        var store = new FirmwareStore(NewFolder(), "");
        Assert.Null(store.TryLoad(file));
        Assert.Equal(rom, await store.GetAsync(file, client, TestContext.Current.CancellationToken));
        Assert.Equal(rom, await store.GetAsync(file, client, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Requests);
        Assert.Equal(rom, new FirmwareStore(store.Folder, "").TryLoad(file));
    }

    [Fact(DisplayName = "Firmware store: a download whose digest does not match is refused and not kept")]
    public async Task RefusesWrongDigest()
    {
        var file = new FirmwareFile("image.bin", "a test image", new Uri("https://example.com/image.bin"), null,
            Convert.ToHexString(SHA256.HashData([9, 9, 9])));
        using var client = new HttpClient(new OneFileHandler([1, 2, 3]));
        var store = new FirmwareStore(NewFolder(), "");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetAsync(file, client, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(store.Folder, file.Name)));
    }
}
