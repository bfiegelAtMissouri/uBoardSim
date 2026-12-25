// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Net;
using System.Net.Sockets;
using System.Text;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Tests;

/// <summary>CircuitPython's Wi-Fi on the Feather ESP32-S3 TFT, joined to the simulator's access point.</summary>
public class CircuitPythonWifiTests
{
    static CircuitPythonFeather Feather(string code, string? settings = null)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var feather = new CircuitPythonFeather(File.ReadAllBytes(rom), File.ReadAllBytes(image),
            null == settings
                ? new Dictionary<string, byte[]> { ["code.py"] = Encoding.UTF8.GetBytes(code) }
                : new Dictionary<string, byte[]>
                {
                    ["code.py"] = Encoding.UTF8.GetBytes(code), ["settings.toml"] = Encoding.UTF8.GetBytes(settings),
                });
        Assert.SkipUnless(feather.KnownRelease, "The firmware image is not the CircuitPython 10.3.2 release.");
        return feather;
    }

    static bool RunUntil(CircuitPythonFeather feather, Func<bool> condition, double seconds)
    {
        for (double t = 0; seconds > t; t += 0.05)
        {
            if (condition()) return true;
            feather.Run(0.05);
        }
        return condition();
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython is refused a wrong password, joins the access point, gets an address by DHCP, looks up a name, pings the router, and talks TCP and UDP to this computer")]
    public void JoinsAndConnects()
    {
        using var datagrams = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int udpPort = ((IPEndPoint)datagrams.Client.LocalEndPoint!).Port;
        var cancel = TestContext.Current.CancellationToken;
        _ = Task.Run(async () =>
        {
            var received = await datagrams.ReceiveAsync(cancel);
            await datagrams.SendAsync(received.Buffer.Reverse().ToArray(), received.RemoteEndPoint, cancel);
        }, cancel);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        string? fromBoard = null;
        _ = Task.Run(() =>
        {
            using var client = server.AcceptTcpClient();
            using var stream = client.GetStream();
            var buffer = new byte[64];
            int count = stream.Read(buffer);
            fromBoard = Encoding.ASCII.GetString(buffer, 0, count);
            stream.Write("hello computer"u8);
        }, cancel);
        var feather = Feather($$"""
            import wifi, socketpool, time
            time.sleep(2)  # until the computer opens the serial port
            try:
                wifi.radio.connect("ClassroomNet", "wrong password")
            except ConnectionError as e:
                print("refused", e)
            print("joining")
            wifi.radio.connect("ClassroomNet", "secret123")
            print("address", wifi.radio.ipv4_address, wifi.radio.ipv4_gateway, wifi.radio.ipv4_dns)
            print("network", wifi.radio.ap_info.ssid, wifi.radio.ap_info.channel)
            pool = socketpool.SocketPool(wifi.radio)
            where = pool.getaddrinfo("classroom-server", {{port}})[0][4]
            print("where", where)
            print("ping", wifi.radio.ping(wifi.radio.ipv4_gateway) is not None)
            u = pool.socket(pool.AF_INET, pool.SOCK_DGRAM)
            u.settimeout(10)
            u.sendto(b"abc", ("192.168.50.1", {{udpPort}}))
            buffer = bytearray(16)
            n, sender = u.recvfrom_into(buffer)
            print("datagram", str(buffer[:n], "ascii"), sender)
            u.close()
            s = pool.socket(pool.AF_INET, pool.SOCK_STREAM)
            s.settimeout(10)
            s.connect(where)
            s.send(b"hello board")
            buffer = bytearray(64)
            n = s.recv_into(buffer)
            print("reply", str(buffer[:n], "ascii"))
            s.close()
            print("done")
            """);
        var serial = new StringBuilder();
        feather.SerialReceived += text => serial.Append(text);
        var log = new StringBuilder();
        var accessPoint = new VirtualAccessPoint { Ssid = "ClassroomNet", Password = "secret123" };
        // This computer, by name: its own address stands for the router's.
        accessPoint.Names["classroom-server"] = IPAddress.Loopback;
        accessPoint.Log += text => log.AppendLine(text);
        Assert.True(feather.EnableWifi(accessPoint));
        Assert.True(RunUntil(feather, () => serial.ToString().Contains("done") || serial.ToString().Contains("Error"), 60),
            "No end: " + serial + log);
        Assert.Contains("refused Authentication failure", serial.ToString());
        Assert.Contains("address 192.168.50.2 192.168.50.1 192.168.50.1", serial.ToString());
        Assert.Contains("network ClassroomNet 6", serial.ToString());
        Assert.Contains($"where ('192.168.50.1', {port})", serial.ToString());
        Assert.Contains("ping True", serial.ToString());
        Assert.Contains($"datagram cba ('192.168.50.1', {udpPort})", serial.ToString());
        Assert.Contains("reply hello computer", serial.ToString());
        Assert.Equal("hello board", fromBoard);
        Assert.Equal(IPAddress.Parse("192.168.50.2"), accessPoint.BoardAddress);
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: with settings.toml, CircuitPython joins at startup, and its web workflow answers HTTP from the access point")]
    public void WebWorkflow()
    {
        var feather = Feather("""
            import time
            while True:
                time.sleep(1)
            """, """
            CIRCUITPY_WIFI_SSID = "ClassroomNet"
            CIRCUITPY_WIFI_PASSWORD = "secret123"
            CIRCUITPY_WEB_API_PASSWORD = "hunter2"
            """);
        var accessPoint = new VirtualAccessPoint();
        Assert.True(feather.EnableWifi(accessPoint));
        Assert.True(RunUntil(feather, () => null != accessPoint.BoardAddress, 30), "No address.");
        var connection = accessPoint.ConnectToBoard(80);
        var reply = new StringBuilder();
        bool closed = false;
        connection.Received += bytes => reply.Append(Encoding.ASCII.GetString(bytes));
        connection.Closed += () => closed = true;
        connection.Send("GET /cp/version.json HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"u8);
        Assert.True(RunUntil(feather, () => closed, 30), "No end: " + reply);
        Assert.StartsWith("HTTP/1.1 200", reply.ToString());
        // The body comes in chunks: each a size in hexadecimal on a line, then the bytes.
        string body = System.Text.RegularExpressions.Regex.Replace(reply.ToString(), "\r\n[0-9A-Fa-f]+\r\n", "");
        Assert.Contains("\"board_id\": \"adafruit_feather_esp32s3_tft\"", body);
        Assert.Contains("\"ip\": \"192.168.50.2\"", body);
        Assert.Equal("ClassroomNet", feather.Radio.Wifi!.RequestedSsid);
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython scans and finds the access point, starts its own access point, which a computer joins by DHCP, and serves TCP to that computer")]
    public void ScansAndServesItsOwnAccessPoint()
    {
        var feather = Feather("""
            import wifi, socketpool, time
            time.sleep(2)  # until the computer opens the serial port
            for network in wifi.radio.start_scanning_networks():
                print("found", network.ssid, network.channel, network.rssi)
            wifi.radio.stop_scanning_networks()
            wifi.radio.start_ap("FeatherNet", "password123")
            print("access point", wifi.radio.ipv4_address_ap)
            pool = socketpool.SocketPool(wifi.radio)
            s = pool.socket(pool.AF_INET, pool.SOCK_STREAM)
            s.bind(("0.0.0.0", 5000))
            s.listen(1)
            print("listening")
            c, sender = s.accept()
            print("from", sender)
            for joined in wifi.radio.stations_ap:
                print("station", joined.mac_address.hex(), joined.rssi, joined.ipv4_address)
            c.send(b"hello from the feather")
            c.close()
            print("done")
            """);
        var serial = new StringBuilder();
        feather.SerialReceived += text => serial.Append(text);
        Assert.True(feather.EnableWifi(new VirtualAccessPoint { Ssid = "ClassroomNet" }));
        var station = feather.Radio.Station!;
        Assert.True(RunUntil(feather, () => null != station.Address && serial.ToString().Contains("listening"), 40),
            "No address: " + serial);
        Assert.Contains("found ClassroomNet 6 -45", serial.ToString());
        Assert.Contains("access point 192.168.4.1", serial.ToString());
        Assert.Equal("192.168.4.2", station.Address!.ToString());
        Assert.True(feather.Radio.Wifi!.AccessPointUp);

        var reply = new StringBuilder();
        var connection = feather.Radio.ConnectToBoard(5000);
        connection.Received += bytes => reply.Append(Encoding.ASCII.GetString(bytes));
        Assert.True(RunUntil(feather, () => serial.ToString().Contains("done"), 30), "No end: " + serial);
        Assert.Contains("from ('192.168.4.2',", serial.ToString());
        Assert.Contains("station 027542530001 -45 192.168.4.2", serial.ToString());
        RunUntil(feather, () => 0 < reply.Length, 5);
        Assert.Equal("hello from the feather", reply.ToString());
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython stops its access point and its station and starts them again")]
    public void StopsAndStartsAgain()
    {
        var feather = Feather("""
            import wifi, time
            time.sleep(2)  # until the computer opens the serial port
            for turn in range(2):
                wifi.radio.start_ap("FeatherNet", "password123")
                print("access point", turn, wifi.radio.ap_active)
                time.sleep(1)
                wifi.radio.stop_ap()
                print("stopped", turn, wifi.radio.ap_active)
                wifi.radio.connect("ClassroomNet", "secret123")
                print("joined", turn, wifi.radio.ipv4_address)
                wifi.radio.enabled = False
                time.sleep(0.5)
                wifi.radio.enabled = True
            print("done")
            """);
        var serial = new StringBuilder();
        feather.SerialReceived += text => serial.Append(text);
        Assert.True(feather.EnableWifi(new VirtualAccessPoint { Ssid = "ClassroomNet", Password = "secret123" }));
        Assert.True(RunUntil(feather, () => serial.ToString().Contains("done") || serial.ToString().Contains("Error"), 40),
            "No end: " + serial);
        foreach (int turn in new[] { 0, 1 })
        {
            Assert.Contains($"access point {turn} True", serial.ToString());
            Assert.Contains($"stopped {turn} False", serial.ToString());
            Assert.Contains($"joined {turn} 192.168.50.2", serial.ToString());
        }
    }
}
