# Wi-Fi and Bluetooth

Feathers, the XIAO ESP32C3 and ESP32C6, the Nano ESP32, and the bare ESP32 chips have both. The ESP32-C6, as a XIAO or a bare
chip, has Zigbee and Thread too. A compiled program needs its `.elf` file beside it.

## Wi-Fi

The boards of a design share one room with a router that leads to your computer's network and the internet. By default any network
name and password work. To practice with the right ones, set **Wi-Fi network** and **Wi-Fi password** in a board's settings; a board
that asks for another name does not find it.

CircuitPython can take them from a `settings.toml` beside `code.py`:

```toml
CIRCUITPY_WIFI_SSID = "lab"
CIRCUITPY_WIFI_PASSWORD = "password"
```

Boards on the same network reach one another. **Messages** shows when each joins, and its address.

### Opening a board's web page

When a board runs a web server on port 80, **Messages** gives its address on your computer, such as `http://localhost:8080`. Other
ports are listed under **Board ports** in the settings.

To open it from a phone, check **Let other devices connect** before you run the design. Messages then gives an address for the phone. The phone and
the computer have to be on the same network, and the network has to let its devices reach each other. Many campus networks do not; a home
network or a phone's hotspot does.

> [!WARNING]
> With that box checked, anyone on your network can reach the board's server. It starts unchecked every time.

## ESP-NOW between boards

Boards in a design send one another ESP-NOW messages, with no router and no setting to change. It works from an Arduino program
(`esp_now.h`, or the ESP32_NOW library) and from CircuitPython (`import espnow`). Each board has its own address, which a program
prints with `WiFi.macAddress()` or `wifi.radio.mac_address`. The boards have to be on the same channel, as real ones do.

## Bluetooth between boards

Boards in a design find one another, connect, and exchange data over Bluetooth LE, with no setting to change.

## Zigbee and Thread

Two or more ESP32-C6 in a design talk to one another over Zigbee or Thread. To try it with the Arduino IDE's examples for the XIAO ESP32C6:

1. Open **File > Examples > Zigbee > Zigbee_On_Off_Switch**. Under **Tools**, set **Zigbee Mode** to **Zigbee ZCZR** and
   **Partition Scheme** to **Zigbee ZCZR 4MB with spiffs**, and build it.
2. Open **Zigbee_On_Off_Light** and change `RGB_BUILTIN` to `LED_BUILTIN`, since the XIAO has no RGB LED. Set **Zigbee Mode** to
   **Zigbee ED** and **Partition Scheme** to **Zigbee 4MB with spiffs**, and build it.
3. Put two XIAO ESP32C6 on the breadboard, load one program on each, and press **Run**. After about 10 seconds the switch's serial
   output names the light it found.
4. Press the switch board's BOOT button. The light's LED changes.

The simulated boards reach only one another, not real Zigbee or Thread devices.

## Bluetooth with your phone

Your computer's own Bluetooth can stand in for the board's antenna, so a phone app talks to the simulated board. This works in the
desktop app on Windows and on a Mac.

1. Turn on Bluetooth on the computer and the phone. They do not need to be paired.
2. Give the Feather a Bluetooth program. [bluetooth-test.py](files/bluetooth-test.py) is one to try: save it as `code.py` in a
   new folder and load it.
3. Select the Feather, and under **Bluetooth phones** choose **This computer's Bluetooth**.
4. Press **Run**. **Messages** says what phones can find.
5. On the phone, open a Bluetooth explorer such as nRF Connect and scan. Connect to your computer's name.
6. Open the service that starts with `5b1d0101`. Its first characteristic, a counter, can be read and can notify. Write some text to
   the second, and it appears in the Serial Monitor.

> [!IMPORTANT]
> Write your phone app to look for the **service**, not for the name. Windows shows its own computer name instead of the board's.
> Windows also keeps the Device Information service for itself.

If your computer's Bluetooth cannot do this, or if you need the board's own name and advertising, a second ESP32 board on USB can be
the radio. The [reference](../reference/breadboard.md#bluetooth-le) describes it under "Radio board".
