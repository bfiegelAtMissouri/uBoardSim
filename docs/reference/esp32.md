# The ESP32 chips

What of the ESP32-S3, ESP32, ESP32-S2, ESP32-C3, and ESP32-C6 is simulated.

## The ESP32-S3 chip

`UBoardSim.Esp32` is the ESP32-S3 around the Xtensa core, a C# port of parts of
[esp32sim](https://github.com/mikroverk/esp32sim) (MIT License), an ESP32 emulator in Rust. `Esp32S3` holds two cores on
one `Esp32S3Bus` and boots from the mask ROM's reset vector: the ROM loads the second-stage bootloader from flash at
0x0, the bootloader reads the partition table at 0x8000 and loads the application. The ROM is Espressif's ROM ELF file
(`esp32s3_rev0_rom.elf` from [espressif/esp-rom-elfs](https://github.com/espressif/esp-rom-elfs)), which is not in this
repository.

- Memory: 512 KB of SRAM seen on the instruction and data buses, the ROM, the RTC fast and slow memories, and the
  flash and PSRAM mapped through the 512-entry cache MMU (8 MB and 2 MB unless a board gives other sizes: 4 MB and 2 MB
  on the Feather, 16 MB and 8 MB on the Nano ESP32). A store to flash (a string constant, for example), an address whose
  MMU entry is invalid, and an access while the caches are off, as during a flash write, raise the cache controller's
  interrupts, which end in ESP-IDF's "Cache error" panic as on the chip.
- Timing: an instruction takes the cycles measured on a Feather ESP32-S3 TFT (`tools/measurements/s3_cycles`, and `s3_vector_times` for the vector instructions): 1, and more
  for a taken branch, a wait for the result of the one before, a division, a peripheral's register, and a miss in the
  instruction or data cache. The CPU clock is the one the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal or the 17.5 MHz RC oscillator over PRE_DIV_CNT + 1; 20 MHz after a reset), in rounds of 64
  cycles of a 240 MHz reference clock. The two cores run together (`XtensaCorePair`): the one that is behind runs next, and never an instruction
  that reaches memory, registers, or pins ahead of the other core's time. So a lock, a flag, or a value that one core leaves for the other
  goes over at its cycle; an interrupt from the other core reaches one that only computes up to 16 cycles late. In a design, a core that runs while the other one waits takes several turns at once, with the same
  results (`Esp32S3.BusyChunk`), and a peripheral that the program has not used yet takes no part in the rounds. The APB clock is 80 MHz on the PLL and the CPU's otherwise. While both cores wait
  in WAITI, time skips to the next device deadline. Peripherals see each register access at its cycle, and a round ends where one of them has something due.
- Peripherals: UART0 to UART2 (their FIFOs, breaks, baud rate detection, hardware and software flow control, AT command
  detection, and glitch filter as measured on a Feather, `tools/measurements/s3_uart`), I2C0 and I2C1 as slaves (`tools/measurements/s3_i2c_slave`) and as masters (with stretched and stuck
  lines, time-outs, and arbitration as measured, `tools/measurements/s3_i2c`), USB Serial/JTAG, the system timer, the two timer groups with their watchdogs, the
  interrupt matrix, GPIO, RTC_CNTL with the RTC watchdog and light and deep sleep (waking on the RTC timer, EXT0, EXT1,
  a GPIO, or a UART's edges, and refused when the wakeup is there already), eFuse, SYSTEM (core 1's control and the CPU-to-CPU interrupts), the cache controller, the SPI memory
  controller (flash and PSRAM commands: the quad PSRAM's ID, and the octal PSRAM's mode registers, whose density in
  MR2 follows the PSRAM's size, so ESP-IDF's octal driver finds 4, 8, 16, or 32 MB), SHA (register and DMA modes; SHA-1, SHA-224, SHA-256, SHA-384, SHA-512,
  SHA-512/224, and SHA-512/256), AES (typical and DMA modes, without GCM), RSA, HMAC with eFuse keys, the digital
  signature block (decrypting its parameters as ESP-IDF's configure_ds.py encrypts them), eFuse programming and
  reading (keys and their purposes kept across resets), the analog I2C master, the RMT transmitters (finished frames
  are reported as WS2812 bits, which is how a NeoPixel reads them) and receivers (recording a pin's levels as
  symbols), SPI2 and SPI3 as masters (each transaction takes its time at SPI_CLOCK's rate, and its chip selects, clock, and one, two, or four data lines are on their pins as measured, `tools/measurements/s3_spi`) and as slaves that follow the clock and chip select on their pins, in full duplex and with the half-duplex commands (`tools/measurements/esp_spi_device`), I2C0 and I2C1 as masters (the command list, the
  FIFOs, and the bus time from the SCL timing registers), I2S0 and I2S1 as masters or, but for PDM, slaves (standard, TDM, and PDM modes, with
  PCM samples on the memory side, and their lines and master clock on the pins), TWAI (CAN 2.0 bit by bit on its TX and RX signals: synchronization, stuff bits, arbitration, acknowledgment, error
  and overload flags, error counters, bus-off, the acceptance filter, and the 64-byte receive buffer, as measured on a XIAO ESP32C3 and
  an ESP32-C6, `tools/measurements/can_lines`), the LCD and camera controller (i80 transactions and RGB frames on its pins, a camera's
  signals from its pins, and the converters between RGB565 and YUV, as measured, `tools/measurements/s3_lcd_cam`), the SD/MMC host with its FIFO and internal DMA (`SdCard` is the card; its commands and blocks take the clocks measured in `tools/measurements/s3_sd_host`, and its lines are not on the pins), the LED PWM controller
  (`Ledc.Output` gives the frequency and duty cycle on a pin), the sigma-delta modulator (bits on its pins, at the chip's density), the two motor control PWM
  units (timers with synchronization, comparators, generators, dead time, the carrier, the fault handler, and
  capture), the SAR ADCs as their RTC controller converts (`SarAdc`: the code that ESP-IDF's curve-fitting
  calibration turns back into the pin's voltage) and as their digital controller streams them to DMA (`AdcStream`), the
  temperature sensor, the touch pads (`RtcControl.TouchReading`; the scan with its thresholds, its interrupts, and
  wakeup from sleep), the pulse counter (counting edges on input pins), the RTC GPIOs (with their interrupts) and the
  RTC I2C controller, the ULP coprocessors (the ULP-FSM's instruction set and an RV32IMC ULP-RISC-V core, started by
  the ULP timer, waking the chip, and taking interrupts from its exceptions and the RTC peripherals), UHCI0 (frames
  between DMA and a UART: plain, with SLIP separators and escapes, or as packets with a header, sequence and
  acknowledgment numbers, a header checksum, and a CRC; and the quick-send registers), the general DMA controller for
  SPI, I2S, LCD_CAM, UHCI, the ADC, AES, and SHA, and the USB-OTG controller in device mode, with its internal DMA (as CircuitPython uses it) or through its FIFOs (as Arduino does). The RTC
  controller's interrupts reach the CPUs as the RTC_CORE source. Any scanned touch pad wakes the chip while the RTC
  peripheral power domain stays on in sleep (RTC_CNTL_PWC PD_EN clear), and only the sleep pad when it is powered
  down, as Espressif describes it. Espressif does not document UHCI's packet mode or the ULP-RISC-V's interrupt
  details, so they follow measurements on a Feather ESP32-S3 TFT: the packet layout is the Bluetooth three-wire UART
  header with CRC-16/CCITT (polynomial 0x1021, initial value 0xFFFF, input bits reflected); the ULP-RISC-V reaches the
  RTC registers at the addresses ESP-IDF's RISCV_REG_CONV gives (SENS at 0xC800, for example); its peripheral
  interrupt is a level that latches only outside a handler; its core timer counts but raises no interrupt; and its
  instruction times (4 cycles, 10 for loads and stores, 7 for taken branches and jumps) are fitted to two
  measurements, so they are approximate. Not modeled: the Wi-Fi radio (the MAC answers only what
  ESP-IDF waits for during start-up; see Wi-Fi and Bluetooth below); UHCI's FIFO timeouts (HUNG_CONF), beyond
  the RX_HUNG an incomplete packet raises; and the STATE0 values the chip showed for packet headers giving lengths
  near 3000 bytes. Blocks not listed from 0x60000000 to 0x600CFFFF are register memory; an address with
  nothing there, the World Controller's at 0x600D0000 among them, reads 0 and ignores writes, as on a Feather
  (`tools/measurements/s3_faults`).
  `Esp32S3.ScheduleIn` runs an action at a time in emulated time, as a part driving a waveform on a pin does.
- Reset: a software or watchdog reset the program requests, a wake from deep sleep, or `Esp32S3.Reset` (a board's reset
  button) resets the cores and all peripherals and boots the ROM again. A CPU reset (`esp_restart`,
  or a watchdog's CPU reset stage) leaves the peripherals as they are. Memory keeps its contents in all but a power-on
  and a deep sleep, which lose the internal SRAM. Resets other than power-on and the RTC watchdog's RTC reset keep the RTC domain (its registers, memory, and time). The USB-OTG
  controller is reset in place, so that the host on its cable sees the device disconnect and enumerates it again. While
  the chip sleeps, its cores stop and only the RTC slow clock runs; it wakes after the waits that RTC_CNTL's TIMER
  registers set, and light sleep, deep sleep, and a restart take the times measured on a Feather
  (`tools/measurements/s3_sleep`).
- USB: `UsbLink` is the cable, splitting transfers into transactions in 1 ms frames and retrying NAKed ones in the
  next frame. `UsbComputer` is a computer with a terminal open and the device's drive mounted: it enumerates the
  device, finds its CDC-ACM serial interface, raises DTR, polls for output, and sends typed input; and it reads and
  writes the mass storage drive with SCSI commands (bulk-only transport). `EditDrive` reads the whole drive, lets the
  caller change its files, and writes back the blocks that changed, as saving a file in an editor does: CircuitPython
  then reloads. Moving data takes no time on either side.
- Board: `FeatherEsp32S3Tft` is the Adafruit Feather ESP32-S3 TFT: the chip with 4 MB of flash and 2 MB of PSRAM, the
  `St7789Display` part on the SPI controllers with CS on GPIO7, DC on GPIO39, and RST on GPIO40, the 240 x 135 window of
  the display's frame memory that the panel shows (`GetScreenPixel`), the TFT backlight's brightness from GPIO45
  (`Backlight`), the NeoPixel's color from the RMT frames sent to GPIO33 while NEOPIXEL_POWER (GPIO34) drives high
  (`NeoPixel`), the red LED on GPIO13 and any other pin's drive (`DutyCycle`, `PwmOutput`, `OutputLevel`), the BOOT
  button on GPIO0 (`SetBootButton`), the RESET button (`PressReset`), serial bytes on the pins a UART is routed to, TX
  on GPIO1 and RX on GPIO2 (`SerialTransmitted`, `SendSerial`; what the board sends takes its time at the baud
  rate, and what it is sent arrives at once), I2S frames on the pin an I2S
  controller's data output is routed to and samples for a microphone on its data input (`AudioFrameSent`,
  `AudioInput`), the LCD controller's output and a camera's frames (`LcdTransaction`, `LcdFrameSent`,
  `SendCameraFrame`), microSD cards on the SD/MMC host (`InsertSdCard`) or on the SPI bus (`AttachSpiSdCard`), the
  MAX17048 fuel gauge
  (`Battery`), the USB port, and the CIRCUITPY drive in flash (`OpenFatPartition`), which can be prepared before
  running, so that a course starts every student from the same files. `AddI2cDevice` connects a part to the STEMMA QT
  connector; both I2C controllers reach it, whatever pins the program routes them to. `SetVoltage` applies a voltage to
  a pin for the ADC, `SetTouch` touches a touch pad, and `DieTemperature` sets what the temperature sensor measures.
- Layouts: `FeatherLayout` gives a Feather's board pins: the TFT's (`FeatherLayout.Tft`, the default) and the Reverse
  TFT's (`FeatherLayout.ReverseTft`), each with its TFT, NeoPixel power, TFT_I2C_POWER, serial, and I2C pins, its
  header pins (`HeaderPins`), and its buttons (`Buttons`: BOOT on the TFT; D0, D1, and D2 on the Reverse TFT).
  `FeatherEsp32S3Tft`, `FeatherSession`, `CircuitPythonFeather`, and `FirmwareFeather` take one, and `SetButton`
  presses and releases a button (`SetBootButton` presses the first). The board's 10 kΩ pull-ups hold SCL and SDA high
  while TFT_I2C_POWER drives high (`Gpio.SetBoardPullUp`), as CircuitPython's check for pull-ups expects.
- Board: `ArduinoNanoEsp32` is the Arduino Nano ESP32 (ABX00083): the chip as the u-blox NORA-W106-10B module carries
  it (the ESP32-S3R8, with 8 MB of octal PSRAM inside) with 16 MB of flash, the Nano's headers (`AnalogHeader` and
  `DigitalHeader`, with Arduino's labels and their GPIOs), the core's Arduino pin numbers (`ArduinoPins`, `GpioOf`, and
  `ArduinoPinOf`, as the core's io_pin_remap.cpp gives them), LED_BUILTIN on GPIO48 (`BuiltinLed`), the common-anode RGB
  LED on GPIO46, GPIO0, and GPIO45 (`RgbLed`, lit while a pin drives low), the B1 pin on GPIO0 (`SetB1Grounded`), the
  RESET button (`PressReset`), the USB-C port to the USB-OTG controller (`PlugIn`), I2C and SPI devices
  (`AddI2cDevice`, `SpiDevice`), and voltages for the ADC (`SetVoltage`). The app opens it in a window (Boards >
  Arduino Nano ESP32), and a design has it on the breadboard: `ConnectComputer`, `UsbWritten`, and `Type` are a computer's
  serial monitor on the USB-C port, and `Radio` is the board's Wi-Fi and Bluetooth.
- Programs: `FlashLoader` plans what to write into flash from the files a build makes (see the Feather window's Load
  program), `AppImage` reads program images and makes one from an ELF file as esptool's elf2image does, and
  `FirmwareFeather` runs the plan on the Feather with the STEMMA QT sensors and the USB port, as `CircuitPythonFeather`
  runs CircuitPython (both are `FeatherSession`s).
- Wi-Fi: `WifiBridge` puts a program on a simulated network at the edge of Espressif's Wi-Fi driver, by hooking the
  driver's functions through the program's symbol table (`FirmwareHooks`), on the ESP32-S3, the classic ESP32, the ESP32-C3, and the ESP32-C6. The
  frames the program's network stack hands the driver go to a `NetworkHost`, and the host's frames go in as the driver
  would deliver them, into memory from the program's own `malloc`. Each of the program's two interfaces has a host
  (`BoardRadio.EnableWifi`, which a Feather's session, `XiaoEsp32C3`, `Esp32C6Board`, and `ArduinoNanoEsp32` have as `Radio`, and `MksDlc32.EnableWifi`). A `VirtualStation` joins the program's own access point once
  the driver has started it. The program's station joins a `VirtualAccessPoint`: `esp_wifi_connect`,
  `esp_wifi_disconnect`, and `esp_wifi_stop` post the events the driver would (`WIFI_EVENT_STA_CONNECTED` and
  `WIFI_EVENT_STA_DISCONNECTED`, with reason 202 for a password the access point refuses and 201 for a network name it
  does not have) through `esp_event_post`; `esp_wifi_sta_get_ap_info` describes the access point (channel 6, RSSI
  -45 dBm, WPA2-PSK with a password); and `esp_wifi_scan_start` finds it when the scan's channel and name allow,
  reported by `esp_wifi_scan_get_ap_num` and `esp_wifi_scan_get_ap_records`. Events go to the `WIFI_EVENT` base, read
  from its variable or, without that symbol (FluidNC's table), learned when the program registers a handler for it.
  Functions a program's build left out (`esp_wifi_disconnect`, when nothing calls it) are not needed. `HookedCore`
  knows how each kind of core calls: on an Xtensa core a hook returns through the closing RETW.N of a small function in
  the table, in internal RAM if there is one (an ELF file's table gives each function's size); on a RISC-V core, through
  the return address in ra. The access point's DHCP server, name service (its `Names`, then this computer's), and
  address translation to this computer's sockets are described under the Feather window; `ConnectToBoard` (through
  the access point the board joined, if it has, else through its own) and `PortForwarder` open connections to the
  board. CircuitPython publishes no
  symbol table, so the app keeps one (`Firmware/CircuitPython-10.3.2-feather_esp32s3_tft.addrinfo`) for the image it
  ships, taken from a build of the same source whose code lies at the same addresses as the release's: each function
  in the table begins with the same bytes in both images (compared up to 24 bytes; `tools/gen_circuitpython_symbols.py`
  writes the table from such a build). `CircuitPythonFeather.EnableWifi`
  uses it only for that image, which it recognizes by its SHA-256, and for the Reverse TFT's image a table made from
  this one by finding each function's bytes in that image (`tools/match_circuitpython_symbols.py`). `tools/add_station_list_symbol.py` added
  `esp_wifi_ap_get_sta_list` to both, through which a program asks its access point for the boards and the computer on it.
- Pins inside the chip: a pin that carries a peripheral's output (LEDC, a UART's TX, I2C, SPI, or the RMT's transmitters) feeds
  the chip's own inputs, as a pad's input does whether its output is on or not. While something listens to such a pin (its
  interrupt, or a PCNT, RMT receive, or MCPWM capture input routed to it) or a design's net follows it, the peripheral
  reports every edge with its age, and `Gpio` hands the edges on in order once all devices have counted the same time, so
  none is lost between the cores' rounds and each is timed to the tick. Otherwise it reports none, and costs nothing. The
  ESP32-C3's works the same way.
- Bluetooth LE: `BluetoothBridge` gives a program on the ESP32-S3, ESP32-C3, or ESP32-C6 a controller in place of Espressif's, at the functions of
  esp_bt.h through which every host stack talks to it (`esp_vhci_host_send_packet` and the rest; the C6's differ, see its section), by hooking them as the
  Wi-Fi bridge does. `BleController` is that controller: it takes the commands of the Host Controller Interface and answers
  as the Feather's did, command by command (`tools/measurements/ble_hci`), advertises and scans with the legacy and the extended
  commands, and holds up to nine connections (`BleLink`), whose events, packet lengths, and order of packets follow
  measurements between a Feather and an ESP32-C6. Controllers on one `BleAir` hear one another; `CircuitSimulation.BluetoothAir`
  is a design's. Its packets reach the program on a task of the controller's, as Espressif's do.
  `tools/find_bluetooth_in_image.py` found the functions in CircuitPython's images. `tools/bluetooth_radio` is a sketch that makes an
  ESP32-S3 or ESP32-C3 board a controller on USB, with which the measurements were made.
- Bluetooth through a real radio: `RadioBoard` passes the Host Controller Interface's packets between a program and an ESP32 board on
  a serial port that runs `tools/bluetooth_radio`; `CircuitSimulation` gives it to the first board with Bluetooth.
- Bluetooth to phones: `BluetoothGateway` offers a board through an `IComputerBluetooth`, the computer's own: `MacBluetooth`
  (`src/UBoardSim.Bluetooth.Mac`, Core Bluetooth through the Objective-C runtime) or `WindowsBluetooth`
  (`src/UBoardSim.Bluetooth.Windows`, Windows's GATT server). On the air it is a client of its own, `BleHost` and `BleConnection`, which
  finds a board's services, reads, writes, subscribes, and pairs. `CircuitSimulation.OfferBluetooth` starts one for a design.
- Wi-Fi between boards: `WirelessNetwork` is the room several boards share, with a router (`VirtualAccessPoint`) or
  none; `BoardRadio.EnableWifi` puts a board on one, and each needs a MAC address of its own (`mac` in the
  boards' constructors). `WifiBridge.Log` tells what a board's Wi-Fi did. Joining, a refusal, a scan, and noticing a
  lost access point take the time they took on three boards (`WifiBridge.JoinSeconds` and the others).
  `CircuitSimulation.WifiNetwork` is a design's. `tools/find_function_in_image.py` found three functions of the Wi-Fi
  driver that CircuitPython's symbol tables lacked, by their likeness to an Arduino build's.
- ESP-NOW: `WifiBridge` (WifiBridge.EspNow.cs) stands in for Espressif's library at its functions (`esp_now_init`, `esp_now_send`, and
  the rest). The library's own code keeps the peers and refuses what it would; the bridge carries the message to the boards of the
  `WirelessNetwork` that are on the channel, and calls the program's send and receive functions. A message takes the time measured
  between a XIAO ESP32C3 and an ESP32-C6 (`tools/measurements/esp_now`): 1.3 ms and 8 us a byte with its acknowledgment, and 24 ms to
  fail when nobody answers. A message whose keys do not match is acknowledged and not heard, as on the boards.
  `tools/gen_espnow_symbols.py` added the functions to the tables of CircuitPython's images.
- Storage: `FatVolume` formats, lists, reads, writes, and deletes files on a FAT12, FAT16, or FAT32 file system in
  memory, with long file names, at the start of a disk or in the first partition of its master boot record. It formats
  FAT12 and FAT16 with the layout FatFs gives CircuitPython's drive, and FAT32 (`FormatFat32`) with 32 reserved
  sectors, two FATs, and the root directory in cluster 2. A FAT32 volume it wrote passed `fsck.fat`, and it read a
  file that mtools had copied onto a volume `mkfs.fat` made.

## The classic ESP32 chip

`UBoardSim.Esp32.Classic` is the ESP32 (ESP32-D0WD-V3, chip revision 3.0) as the MKS DLC32 V2.1 carries it in an
ESP32-WROOM-32E module, also ported from parts of esp32sim. `Esp32` holds two LX6 cores on one `Esp32Bus` and boots from
the mask ROM (`esp32_rev300_rom.elf` from espressif/esp-rom-elfs, not in this repository): the ROM loads the
second-stage bootloader from flash at 0x1000, which reads the partition table at 0x8000 and loads the application.

- Memory: the internal SRAM (SRAM1 on both buses, its words reversed on the instruction bus), the ROM, the RTC fast and
  slow memories, and 4 MB of flash mapped through each CPU's own cache MMU (64 KB pages) at 0x3F400000 on the data bus
  and 0x400D0000 on the instruction bus. The peripherals are also reached through their AHB addresses at 0x60000000.
- Timing: each core runs one instruction per cycle of the CPU clock the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal or the 8 MHz RC clock divided by SYSCON's divider), in rounds of 64 cycles, in which the two cores run together (`XtensaCorePair`). Time is
  kept in ticks of a 240 MHz reference clock, and the APB clock is 80 MHz on the PLL. While both cores wait in WAITI,
  time skips to the next device deadline.
- Peripherals: DPORT (the interrupt matrix, the APP CPU's reset, clock, and stall, and the cache controls), UART0 to
  UART2 (`ClassicUart`, the S3's `Uart` with the classic registers, sending and receiving bit by bit), the GPIO matrix
  and IO_MUX (pull resistors, pin interrupts on what a part or the chip itself drives, the routing of peripheral
  signals, the RTC GPIOs, and pad hold), RTC_CNTL (reset causes, the RTC timer, the RTC watchdog, and light and deep
  sleep waking on the RTC timer, EXT0, EXT1, a GPIO (light sleep), or the touch sensor), the RTC controller's one-shot
  ADC conversions (`ClassicAdc`: the voltages `Esp32.SetVoltage` puts on the pins, as codes ESP-IDF's calibration reads
  back), the two DACs with their cosine generator (`ClassicDac`), the touch sensor (counts for the pads
  `Esp32.SetTouched` puts a finger on), the two timer groups (two timers, the watchdog, and the slow clock calibration
  each), eFuse (the MAC address and chip revision), SHA (SHA-1, SHA-256, SHA-384, and SHA-512 in its register mode), AES
  and RSA (`ClassicAes`, `ClassicRsa`, finishing at once), the SPI0 and SPI1 flash controllers, I2S0 and I2S1 as
  transmitters and receivers, masters or slaves, fed by the CPU through their FIFOs, as FluidNC's I2S stepping does, or
  by their DMA descriptor chains, as ESP-IDF's I2S drivers do, and I2S0's PDM, ADC, and DAC modes (`ClassicI2s`; see
  below), the ADCs' digital controller (`ClassicSyscon`), the LED PWM controller with its fades and interrupts
  (`ClassicLedc`), SPI2 and SPI3 as masters and slaves with their DMA descriptors, bit by bit on their lines
  (`ClassicSpi`), I2C0 and I2C1 as masters and slaves (the S3's `I2c` in the classic layout, `I2c.ForEsp32`), the RMT's
  eight channels, sending with a carrier or receiving (`OlderRmt.ForEsp32`, which reports each frame sent as WS2812
  bits), the pulse counter's eight units (`ClassicPcnt`), the two motor control PWM units (`Mcpwm.ForEsp32`), and TWAI
  (`Twai`, bit by bit). Pads carry, through the GPIO matrix or their IO_MUX functions, the UARTs', I2C's, SPI2's
  and SPI3's, and I2S's lines, the RMT's symbols, carrier, and idle level, and LEDC's and MCPWM's PWM waves, each edge
  at its own time, and the UARTs, I2C, SPI, I2S, and the RMT read their inputs from the pads, and GPIO_PINn's PAD_DRIVER
  makes a pad open drain. The flash is busy for a data sheet's typical erase and program times. The Wi-Fi MAC, the radio
  front end, SLC, and the analog I2C master answer only what ESP-IDF waits for during start-up, so Wi-Fi starts without
  sending or receiving. Blocks not listed are register memory.
- I2S0: each frame is two channel slots of TX_BITS_MOD BCK periods, sent as `I2sFrame` (the data and WS levels in each
  period), so a receiver such as the DLC32's 74HC595 sees the bits the pins would carry, with the Philips format's
  one-period delay (TX_MSB_SHIFT) and PCM short frames (TX_SHORT_SYNC). The same bits are on the pads that carry BCK,
  WS, and DATA_OUT23. TX_FIFO_MOD sets how FIFO words become samples (16-bit pairs in one word, 16-bit single, 32-bit
  pairs in two words, 32-bit single), and TX_CHAN_MOD the modes that send one channel on both. The ESP32 Technical
  Reference Manual leaves the order of the 16-bit halves and the meaning of TX_MSB_RIGHT unclear, and ESP-IDF notes that
  the hardware differs from the manual there, so the model follows what ESP-IDF's drivers and FluidNC configure (with
  TX_MSB_RIGHT set, the left sample is a word's low half); `tests/Sketches/Dlc32I2s` is the sketch to check it on a real
  board. With DMA, descriptors (lldesc_t) are read in order into the 64-word FIFO, with OUT_DONE, OUT_EOF (when an EOF
  descriptor's last word is sent, or when it enters the FIFO), OUT_TOTAL_EOF at the end of a chain, the owner check and
  write-back, and rings read round and round. BCK comes from the 160 MHz PLL clock or the audio PLL and the CLKM and BCK
  dividers. The receiver takes the same formats from DATA_IN15 into its own FIFO and descriptors.
  `tests/Sketches/ClassicSlaves` runs ESP-IDF's drivers on both sides.
- Reset: a software or watchdog reset of the chip, or `Esp32.Reset` (the board's reset button), resets the cores and
  peripherals and boots the ROM again; a CPU reset restarts one core alone, and DPORT's reset bits one peripheral. A
  power-on loses every memory and a deep sleep the SRAM; the other resets keep them. Resets other than power-on,
  brown-out, and the RTC watchdog's keep the RTC domain and the strapping pins' sample. At a flash boot timer group 0's
  watchdog and the RTC watchdog run until the program turns their flash boot mode off.
- Board: `MksDlc32` is the MKS DLC32 V2.1: UART0 through the CH340 to the USB port (`Type`, `SerialReceived`), the
  74HC595 on GPIO16 (shift clock), GPIO21 (data), and GPIO17 (latch), clocked by the levels the program drives on
  those pins as GPIO or by whichever I2S0 signals the GPIO matrix routes to them, one BCK period at a time
  (`Outputs`), the three A4988 drivers counting steps while enabled
  (`Position`, `Stepped`), the limit switches on GPIO36, GPIO35, and GPIO34 and the probe on GPIO22 with pull-up
  resistors (`SetLimit`, `Probe`), the machine whose carriages the drivers move and which close the limit switches
  (`Machine`, `MachineAxis`, `MachineAttached`), the laser output on GPIO32 (`Laser`), the flash as the program left
  it (`Flash`), the microSD socket on SPI2 with its chip
  select on GPIO15 (`InsertCard`, `RemoveCard`; the card is the `SdCard` part in SPI mode), and FluidNC's XMODEM upload
  (`Upload`).
- Programs: `FlashLoader` and `AppImage` take `EspChip.Esp32` for the classic chip: its flash address ranges, its
  bootloader offset of 0x1000, and the chip revisions its builds accept.

## The ESP32-S2 chip

No board in uBoardSim has this chip, and nothing below has been measured on a real one: it follows Espressif's manual.

`Esp32S2` in `UBoardSim.Esp32` is the ESP32-S2. It holds one LX7 core on an `Esp32S2Bus` and boots from the mask ROM
(`esp32s2_rev0_rom.elf` from espressif/esp-rom-elfs, not in this repository): the ROM loads the second-stage bootloader
from flash at 0x1000, which reads the partition table at 0x8000 and loads the application. Most of its peripherals
are the ESP32-S3's models; where the S2's register layout differs, `OffsetMappedDevice` moves the registers to the
S2's offsets.

- Memory: 320 KB of SRAM seen on the instruction bus (0x40020000) and the data bus (0x3FFB0000), the 128 KB ROM (its
  upper half also on the data bus at 0x3FFA0000), the RTC fast and slow memories, and 4 MB of flash and 2 MB of PSRAM
  mapped through the 384-entry cache MMU (six regions of 64 pages of 64 KB). Cache timing is not modeled.
- Timing: the core runs one instruction per cycle of the CPU clock the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal divided by SYSCLK_CONF's divider), in turns of 64 instructions. Time is kept in ticks of
  a 240 MHz reference clock, and the APB clock is 80 MHz on the PLL. While the core waits in WAITI, time skips to the
  next device deadline.
- Peripherals: UART0 and UART1, the two timer groups with their watchdogs (the S2's LACT timer is register memory),
  RTC_CNTL with its sensors block (`RtcControl`), the GPIO matrix and IO_MUX, eFuse, SPI0 and SPI1, AES, SHA, and RSA,
  all as on the ESP32-S3; the S2's own system timer (`Esp32S2Systimer`: one 64-bit counter that gains the PLL or
  crystal step each APB clock, and three comparators), SYSTEM registers with the CPU-to-CPU software interrupts
  (`Esp32S2SystemRegisters`), interrupt matrix (95 sources, one core), and cache controller (`Esp32S2Extmem`, whose
  operations finish at once); the analog I2C master, with the bandgap offset calibration reading as done; and the
  ESP32-S3's USB-OTG controller, which `Esp32S2.PlugIn` connects to a USB host such as `UsbComputer`; and the S2's
  RMT as a transmitter (`OlderRmt.ForEsp32S2`, which reports each frame as WS2812 bits); I2C0 and I2C1 (the S3's `I2c` in the
  S2's layout, `I2c.ForEsp32S2`) and SPI2 and SPI3 with their own DMA (the classic ESP32's `ClassicSpi` with
  `SpiLayout.Esp32S2`), as masters; LEDC (`LedcLayout.Esp32S2`); and I2S0 as a transmitter (`ClassicI2s.ForEsp32S2`).
  Blocks not listed, among them the Wi-Fi MAC, PCNT, TWAI, and the ADCs' digital controller, are register memory (the
  RTC ADC controllers are `RtcControl`'s, with the ESP32-S3's 12-bit codes).
- Reset: a software or watchdog reset, or `Esp32S2.Reset`, resets the core and peripherals and boots the ROM again;
  memory keeps its contents, and resets other than power-on keep the RTC domain.
- CircuitPython for the LOLIN S2 Mini and the ESP32-S2-DevKitC-1 boots and answers at its REPL over USB, and the
  DevKitC's status NeoPixel shows through the RMT.
- Core: the ESP32-S3's LX7 without the options the S2's core-isa.h leaves out (zero-overhead loops, MAC16, booleans,
  floating point, and S32C1I), whose instructions take IllegalInstruction as on the chip.
- Not modeled: a board.

## The ESP32-C3 chip

`Esp32C3` in `UBoardSim.Esp32.C3` is the ESP32-C3. It holds one RV32IMC core (`RiscVCpu` with
`RiscVCoreConfiguration.Esp32C3`) on an `Esp32C3Bus` and boots from the mask ROM (`esp32c3_rev3_rom.elf` from
espressif/esp-rom-elfs, for chip revisions v0.3 and later; not in this repository, and `FirmwareStore.Esp32C3Rom`
downloads it): the ROM loads the second-stage bootloader from flash at 0x0, which reads the partition table at 0x8000
and loads the application. The blocks whose registers match the ESP32-S3's are the S3's models; RTC_CNTL, whose
registers from 0x70 on sit elsewhere on the C3, is reached through `OffsetMappedDevice`. The references are the
ESP32-C3 Technical Reference Manual (version 1.4) and ESP-IDF's register headers for the chip.

- Memory: 400 KB of SRAM (SRAM0's 16 KB on the instruction bus only at 0x4037C000, SRAM1's 384 KB on the instruction
  bus at 0x40380000 and the data bus at 0x3FC80000), the 384 KB ROM (its upper 128 KB also on the data bus at
  0x3FF00000), the 8 KB RTC FAST memory, and 4 MB of flash through the cache: 8 MB windows on the data bus (0x3C000000,
  read-only) and the instruction bus (0x42000000), both mapped by one 128-entry MMU table of 64 KB pages. The chip has
  no PSRAM. The peripherals take 32-bit writes; an 8 or 16-bit write is ignored except at a UART FIFO, as on the XIAO
  ESP32C3, and reads of any width return the register's bytes. The Permission Control module is not modeled.
- Timing: instructions, cache misses, and accesses to peripherals take the cycles measured on a XIAO ESP32C3
  (`RiscVTiming.Esp32C3`, `Esp32C3Timing`, tools/measurements/c3_cycles). Code in the RTC fast memory waits for it, a 32-bit word every 2 cycles, and
  loads and stores there take 1 and 2 cycles more than in SRAM (`RtcMemoryPort`). The 16 KB cache reads a line from the flash over the
  clocks that SPI0's settings give, and the core goes on when the word it needs has come. The CPU clock is the one
  the program selects (80 or 160 MHz from the PLL, or the 40 MHz crystal or 17.5 MHz fast RC oscillator divided by
  SYSCLK_CONF's divider), in turns of 64 steps. Time is kept in ticks of a 160 MHz reference clock; the APB clock is 80
  MHz on the PLL, the system timer counts at 16 MHz, and the RTC slow clock runs at 136 kHz. While the core waits in
  WFI with no interrupt offered, time skips to the next device deadline.
- Interrupts: the interrupt matrix routes the 62 sources (numbered by its map registers) to CPU interrupts 1 to 31,
  and the CPU's interrupt controller (`Esp32C3InterruptController`) gives each an enable, a type (level, or edge
  latched until CPU_INT_CLEAR), and a priority; it offers the core the enabled interrupts at or above the threshold,
  and the core takes the highest priority, the lowest number among equals, at mtvec + 4 x n (TRM section 1.5).
- CSRs (`Esp32C3CoreCsrs`): the performance counter (mpcer, mpcmr, and mpccr, counting the cycles outside WFI; the
  mask ROM's 0x800 to 0x802 are the same registers, which the manual does not say but the XIAO shows), the dedicated
  GPIO's CSRs (`DedicatedGpio`, on the GPIO matrix's signals 28 to 35, as measured with the pins' glitch filters in
  tools/measurements/c3_c6_fast_gpio), the trigger CSRs (they hold what is written and never fire), and ustatus (0x000), which the ROM writes and which reads 0.
- Peripherals: UART0 and UART1, the USB Serial/JTAG controller (ESP-IDF's secondary console, also the ROM's), the
  system timer, the two timer groups (one timer each) with their watchdogs, RTC_CNTL with the RTC watchdog and the
  reset cause, the GPIO matrix (the first 22 of the S3 model's pins) and IO_MUX's pulls, eFuse at 0x60008800 (where
  the ROM and ESP-IDF reach it; the manual's Table 3.3-3 gives 0x6001A000) with a MAC address, chip revision v0.4,
  and eFuse block revision v1.3, SPI0 and SPI1 against the flash, the analog I2C master, and SHA, all as on the
  ESP32-S3; and the C3's own SYSTEM registers with the CPU's software interrupts and clock selection
  (`Esp32C3SystemRegisters`), cache controller (`Esp32C3Extmem`, whose operations finish at once), and SYSCON with the
  random number generator (`Esp32C3Syscon`). AES, SHA, RSA, HMAC, and the digital
  signature work, the first three in the times measured on a XIAO ESP32C3 (`Esp32C3EngineTimes`,
  tools/measurements/c3_c6_engine_times). A peripheral whose clock is off or whose reset is held in SYSTEM's registers
  acts as the XIAO's (`ModuleGates`, tools/measurements/c3_c6_clock_gates). The CAN controller is the S3's `Twai`, and the I2S controller and
  the sigma-delta modulator are the S3's models too, on the pins as measured (tools/measurements/c3_c6_pads_and_sound). Blocks not listed, among
  them Assist Debug, are register memory. UHCI is the S3's model, as measured in tools/measurements/c3_c6_uhci. The Wi-Fi MAC and the radio front end answer only what ESP-IDF waits for
  during start-up, as the ESP32-S3's do; `WifiBridge` and `BluetoothBridge` stand in for the radio.
- Student peripherals: the GPIO matrix with the C3's fields (`GpioMatrixLayout.Esp32C3`: a 5-bit pin field, constants
  0x1E and 0x1F, and an 8-bit output signal with SIG_GPIO_OUT_IDX 128; TRM chapter 5), so peripherals read pins
  through it; LEDC (TRM chapter 32), the S3's model with six channels (`LedcLayout.Esp32C3`), whose wave a pin shows
  through `Ledc.Output` and a read of GPIO_IN shows on the pins the matrix routes it to; I2C0 (chapter 28), the S3's model, against the parts on the board's bus and, bit by bit, on its SCL and SDA
  signals; SPI2 (chapter 27),
  the S3's model, whose INT_RAW also takes writes on the C3 (ESP-IDF sets TRANS_DONE through it); the GDMA (chapter
  2), the S3's model with three channels, one interrupt per channel, and its registers from 0x70
  (`GdmaLayout.Esp32C3`), moving SPI2's, AES's, SHA's, and the ADC's data and copying memory (`GdmaTransfers`); the RMT (chapter 33), two transmit and two receive
  channels mapped onto the S3's model (`CompactRmt`); and the ADC controller (chapter 34,
  `SarAdcController`): one-time sampling in the time measured (tools/measurements/c3_c6_analog_times), continuous conversions with their
  filters and monitors as measured (`AdcStream`, tools/measurements/c3_c6_adc_stream), and the codes that a XIAO's calibration turns back
  into the pin's voltage (`AdcCalibration`); and the temperature sensor. ESP-IDF's GPIO, LEDC, I2C master, SPI master (with and without DMA), RMT
  TX, and ADC one-shot drivers run on them. The LEDC and RMT models count the APB clock as 80 MHz, which it is only
  on the PLL. UART0 and UART1 send and receive bit by bit at their baud rate on their TX and RX signals, with RS485 and
  IrDA as measured (tools/measurements/c3_c6_rs485).
- Reset: a software or watchdog reset, or `Esp32C3.Reset`, resets the core, its CSRs, and the peripherals and boots
  the ROM again; memory keeps its contents, and resets other than power-on keep the RTC domain and the eFuses. The
  strapping register samples GPIO9 and GPIO8 at a power-on reset: with GPIO9 (BOOT, or D9 on the XIAO) low, the ROM waits for a
  download, and the program does not start. Sleep and its wakeup sources
  are the ESP32-S3's model; light sleeps end by the timer, a pin, or a UART's edges as a XIAO's do
  (`tools/measurements/c3_c6_sleep`), LEDC goes on in them on the RC_FAST clock, and GPIO0 to 5 end a deep sleep.
- Debugging: `Esp32C3` is an `IRiscVDebugTarget`, with breakpoints, watchpoints, and steps through
  `CoreExecutionControl`, and its watchdogs disabled at a halt with the writes of Espressif's OpenOCD; `RiscVGdbStub`
  serves it to GDB (see [Disassembler and debugger](assembler-and-debugger.md#disassembler-and-debugger)).

`XiaoEsp32C3` in `UBoardSim.Esp32.Boards` is the Seeed Studio XIAO ESP32C3: the chip with 4 MB of flash, its header
pins D0 to D10 (GPIO2, 3, 4, 5, 6, 7, 21, 20, 8, 9, and 10, from Seeed's pin map), the BOOT button on GPIO9, the RESET
button, and USB serial input to the USB Serial/JTAG controller. The board has no LED a program drives. Parts reach
the chip through `AddI2cDevice` (I2C0), `SpiDevice` (SPI2 as a master), `SetVoltage` (the ADC), `PwmOutput` (LEDC),
and `RmtFrameSent`; the pins those peripherals are routed to are not checked. The app opens it in a window (Boards >
Seeed Studio XIAO ESP32C3).

## The ESP32-C6 chip

`Esp32C6` in `UBoardSim.Esp32.C6` is the ESP32-C6. It holds the HP core, an RV32IMAC core (`RiscVCpu` with
`RiscVCoreConfiguration.Esp32C6`), on an `Esp32C6Bus`, and the LP core (`Esp32C6LpCore`), and boots from the mask ROM
(`esp32c6_rev0_rom.elf` from espressif/esp-rom-elfs; not in this repository): the ROM loads the second-stage
bootloader from flash at 0x0, which reads the partition table at 0x8000 and loads the application. The blocks whose
registers match the ESP32-S3's or ESP32-C3's are their models; the C6's PCR, low-power blocks, interrupt controller,
CLINT, cache controller, and analog I2C master are its own (`Esp32C6Blocks.cs`, `Esp32C6LowPower`). The references are
the ESP32-C6 Technical Reference Manual (version 1.2) and ESP-IDF's register headers for the chip.

- Memory: the 512 KB HP SRAM (0x40800000), the 320 KB ROM (0x40000000), the 16 KB LP SRAM (0x50000000), and 4 MB of
  flash through the cache at 0x42000000 (a 16 MB window, read-only), mapped by 256 MMU entries that the program
  reaches through SPI0's SPI_MEM_MMU_ITEM_INDEX and SPI_MEM_MMU_ITEM_CONTENT, with pages of 64, 32, 16, or 8 KB
  (SPI_MEM_MMU_PAGE_SIZE). The instruction and data buses see the same addresses. The chip has no PSRAM. The
  peripherals take 8, 16, and 32-bit accesses; a narrow write merges into the register. The Permission
  Control module is not modeled.
- Timing: the high-performance core's instructions, cache misses, and accesses to peripherals take the cycles measured on
  an ESP32-C6 board (`RiscVTiming.Esp32C6`, `Esp32C6Timing`, tools/measurements/c6_cycles), at the CPU clock the PCR selects (the 40 MHz crystal or
  17.5 MHz fast RC oscillator with its dividers, or the 480 MHz PLL divided to 160, 120, or 80 MHz), in turns of 64
  steps. Time is kept in ticks of a 160 MHz reference clock; each timer group and its watchdog count the clocks that the
  PCR selects for them,
  the system timer counts at 16 MHz, and the RTC slow clock runs at 136 kHz. While the core waits in WFI with no
  interrupt offered, time skips to the next device deadline.
- Interrupts: the interrupt matrix (INTMTX) routes the 77 sources (numbered by its map registers) to CPU interrupts,
  and the interrupt controller (`Esp32C6InterruptController`, at 0x20001000 where the ROM and ESP-IDF reach it) gives
  the 28 external interrupts an enable, a type (level, or edge latched until CPU_INT_CLEAR), and a priority; it offers
  the core the enabled interrupts at or above the threshold, mie must also enable them, and the core takes the highest
  priority, the lowest number among equals, at mtvec + 4 x n (TRM section 1.6). The CLINT (`Esp32C6Clint`) raises
  the machine software interrupt (3) and timer interrupt (7), which come after any external interrupt (section 1.7).
  INTPRI holds the CPU-to-CPU software interrupts and reaches the controller's registers through its own offsets
  (taken to be the same registers, which the manual does not say).
- CSRs (`Esp32C6CoreCsrs`): the ESP32-C3's performance counter, GPIO, and trigger CSRs (4 triggers), mideleg, the
  user trap CSRs, the debug CSRs, and the PMA checker's CSRs, which hold what is written; the core has mie and mip and
  no standard counters.
- Peripherals: UART0 and UART1 (`Esp32C6Uart`, the S3's `Uart` with the C6's registers, bit by bit on their pins, with RS485 and IrDA
  as measured in tools/measurements/c3_c6_rs485), the USB Serial/JTAG controller (ESP-IDF's secondary console, also the ROM's), the
  system timer, the two timer groups (one timer each) with their watchdogs, the GPIO matrix and IO_MUX's pulls, eFuse
  at 0x600B0800 with a MAC address, chip revision v0.1, and eFuse block revision v0.3, SPI0 and SPI1 against the flash,
  and SHA, as on the ESP32-S3; the PCR with the clock selection (`Esp32C6PowerClockReset`), the cache controller
  (`Esp32C6CacheController`, whose operations finish at once), the analog I2C master (`Esp32C6AnalogMaster`), and the
  low-power blocks (`Esp32C6LowPower`: the reset cause in LP_CLKRST, software resets through LP_AON, the RTC timer, the
  RTC watchdog, the random number generator, the PMU's signals between the cores, and the LP UART and LP I2C, Arduino's Serial2 and
  Wire1, on their pins as measured in tools/measurements/c6_low_power_buses, with their interrupts to both cores). AES, SHA, RSA, ECC,
  HMAC, and the digital signature work, the first four in the times measured on an ESP32-C6 (`Esp32C6EngineTimes`), and
  the PCR's clocks and resets act on the peripherals as on the board (`ModuleGates`). The two CAN controllers are the S3's `Twai`, and the I2S
  controller and the sigma-delta modulator are the S3's models too, on the pins as measured (tools/measurements/c3_c6_pads_and_sound). The parallel IO (`ParallelIo`) sends and
  receives on up to 16 pins at each clock, as measured (tools/measurements/c6_parallel_io). Blocks not listed, among them the event matrix and
  Assist Debug, are register memory.
- Wi-Fi and Bluetooth LE: `WifiBridge` and `BluetoothBridge` stand in for the radio, as on the ESP32-S3. Espressif's driver starts
  because the registers it waits for read as done: the baseband's calibrations (`Esp32C6Baseband`), the MAC (`Esp32C6WifiMac`), its
  microsecond counter (`Esp32C6WifiTimer`), and the frequency synthesizer's state behind the analog I2C master. The C6's Bluetooth
  controller is another library than the ESP32-S3's: the bridge lets it set up its memory, and takes the place of its link layer
  (`r_ble_ll_init`), with packets passing at the transport's functions (`r_ble_hci_trans_hs_cmd_tx` and the others,
  `BluetoothBridge.Transport.cs`).
- 802.15.4, for Zigbee and Thread: `Esp32C6Ieee802154` is the radio itself, register by register, so Espressif's driver and the Zigbee
  and OpenThread libraries run on it unchanged. It adds the check sequence and the encryption (CCM*), filters frames by address, sends
  and awaits acknowledgments (also the enhanced ones the program makes), assesses the channel, and measures its energy, in the times
  an ESP32-C6 showed (tools/measurements/c6_radio154); `Esp32C6RadioEventMatrix` starts it at a set time. The manual does not describe
  its registers; they are known from the driver Espressif publishes. Frames pass over an `Ieee802154Air`, bit time by bit time.
- Student peripherals: the GPIO matrix with the C6's fields (`GpioMatrixLayout.Esp32C6`: the S3's 6-bit pin field and
  constants, an 8-bit output signal with SIG_GPIO_OUT_IDX 128; TRM chapter 7); LEDC (chapter 35, `LedcLayout.Esp32C6`:
  six channels, 20-bit resolution, LEDC_CONF at 0x1F0, the clock selected in PCR_LEDC_SCLK_CONF, and fades through
  the ranges of each channel's gamma RAM); I2C0 (chapter 29), the S3's model with its clock in PCR_I2C_SCLK_CONF; SPI2
  (chapter 28), the S3's model; the GDMA (chapter 4, `GdmaLayout.Esp32C6`: three channels from 0x70, separate IN and
  OUT interrupts, links into HP SRAM), moving SPI2's, AES's, SHA's, and the ADC's data and copying memory; the RMT (chapter 37,
  `CompactRmt`); the ADC controller (chapter 39, `SarAdcController`, as on the C3); the pulse counter
  (`Pcnt`, at the C6's 40 MHz APB clock) and the motor control PWM (`Mcpwm`), the S3's models; and the temperature
  sensor. LEDC, I2C0, SPI2, the RMT, PCNT, and MCPWM count a fixed 80 MHz clock (`ClockDomain.Pll80`), divided as the
  PCR's registers say, and their lines are on the pins. ESP-IDF's GPIO, LEDC, I2C
  master, SPI master (with and without DMA), RMT TX, and ADC one-shot drivers run on them.
- LP core (`Esp32C6LpCore`): RV32IMAC at LP_FAST_CLK (20 MHz at reset) on a bus of LP SRAM, HP SRAM, and the
  peripherals (`Esp32C6LpBus`), asleep until the HP core wakes it through the PMU; it starts at 0x50000080, sleeps
  when it asks to, and restarts at the next wakeup when PMU_LP_CPU_SLP_RESET_EN is set. Its one interrupt is the PMU's;
  of its other wakeup and interrupt sources the LP timer and LP IO are modeled
  (`Esp32C6LowPower.Pins.cs`: GPIO0 to 7 as the low-power system's pins).
- Reset: a software or watchdog reset, or `Esp32C6.Reset`, resets the HP core, its CSRs, and the HP peripherals and
  boots the ROM again; memory keeps its contents, and resets other than power-on keep the low-power blocks, the LP
  core, and the eFuses. The strapping register samples GPIO9 (BOOT) and GPIO8 at a power-on
  reset, as the ESP32-C3's does. Light and deep sleep
  (`Esp32C6LowPower.Sleep.cs`) end by the LP timer, a pin, EXT1, a UART's edges, or the LP core, and are refused when the wakeup is
  there already, as measured on an ESP32-C6 (`tools/measurements/c3_c6_sleep`); a deep sleep loses the HP SRAM.
- Debugging: `Esp32C6` is an `IRiscVDebugTarget` for the HP core, with breakpoints, watchpoints, and steps through
  `CoreExecutionControl`, and its watchdogs disabled at a halt; `RiscVGdbStub` serves it to GDB with the C6's CSR
  names (`RiscVGdbStub.Esp32C6CsrNames`).

`XiaoEsp32C6` and `Esp32C6DevKitC1` in `UBoardSim.Esp32.Boards`, on `Esp32C6Board`, are the Seeed Studio XIAO ESP32C6
(4 MB of flash, header pins D0 to D10 on GPIO0, 1, 2, 21, 22, 23, 16, 17, 19, 20, and 18, and the user LED on GPIO15,
from Seeed's pin map) and Espressif's ESP32-C6-DevKitC-1 with an ESP32-C6-WROOM-1-N8 module (8 MB of flash, the GPIOs
of headers J1 and J3, and the RGB LED on GPIO8, from Espressif's user guide); both have the BOOT button on GPIO9, the
RESET button, and USB serial input to the USB Serial/JTAG controller. `Esp32C6Board` connects parts as the XIAO
ESP32C3 does (`AddI2cDevice`, `SpiDevice`, `SetVoltage`, `PwmOutput`, and `RmtFrameSent`), and the DevKitC-1's
`RgbLedColor` is the color of the last WS2812 frame an RMT channel sent while the GPIO matrix routed it to GPIO8.

## The Xtensa core

`UBoardSim.Xtensa` is the processor core of the ESP32-S3: Xtensa LX7 in Espressif's configuration (LX7.0.12, from
the ESP-IDF file `components/xtensa/esp32s3/include/xtensa/config/core-isa.h`). It depends only on `UBoardSim.Debug`
(for a debugger's control of the chip); the chip around it reaches the core through `IXtensaBus` (memory reads, writes, and instruction fetches) and
`XtensaCpu.SetInterruptLine`. The classic ESP32's LX6 cores run on the same core with `XtensaCpu.Lx6` set, which gives
CONFIGID0 and CONFIGID1 the ESP32's values and lets RUR and WUR reach its user registers 234 to 236 (F64R_LO,
F64R_HI, and F64S); other instructions that the LX6 does not have are not refused. A host can hook an address
(`XtensaCpu.SetHook`): its function runs before the instruction there and may send the core elsewhere, which is how
the Wi-Fi bridge (`FirmwareHooks`) runs host code in place of a program's functions and calls the program's own.

- Instructions: the core instruction set; the code density (16-bit) instructions; 64 physical address registers in
  windows of 16, with the window overflow check, the overflow and underflow exceptions, ENTRY, RETW, MOVSP and its
  Alloca exception, and ROTW; zero-overhead loops; MUL16, MULL, MULUH, MULSH, and the 32-bit divides with their
  divide-by-zero exception; MIN and MAX, NSA, SEXT, CLAMPS, SALT; the boolean registers; MAC16 with its 40-bit
  accumulator; S32C1I; L32R with LITBASE; the region protection option, whose closed regions refuse a
  core's accesses; the debug option's two breakpoints and two watchpoints, among them ESP-IDF's at the end of each stack; and single precision floating point with its coprocessor enable (CPENABLE bit 0).
- Exceptions and interrupts: exception architecture 2 (the user, kernel, and double exception vectors, EPC1, DEPC,
  EXCCAUSE, and EXCVADDR); 32 interrupts at the ESP32-S3's levels and types (level, edge, software, timer, and the
  NMI) with PS.INTLEVEL, PS.EXCM, and INTENABLE; the high-priority interrupt levels 2 to 7 with EPCn and EPSn and
  RFI; the CCOMPARE0 to CCOMPARE2 timers; WAITI; and the debug exception for BREAK.
- Timing: CCOUNT counts one cycle per instruction. Instruction timing (load delays, branch penalties, the loop
  buffer) is not modeled.
- Floating point: IEEE 754 single precision in all four FCR rounding modes, with subnormals and FSR's exception flags. A NaN
  result is an operand made quiet (the addend of a multiply-add first, then ft, then fs), or 0x7FC00000. The library's
  sequences for division and square root run step by step (`XtensaCpu.FloatSteps.cs`): DIV0.S and SQRT0.S look up a first
  approximation of 7 bits, MADDN.S refines it, and MKDADJ.S, ADDEXPM.S, ADDEXP.S, and DIVN.S scale and round the result. All
  of these, and RECIP0.S and RSQRT0.S, give what a Feather ESP32-S3 TFT gave (`tools/measurements/s3_float`).
- Vector extension (the ESP32-S3's cores only): all 217 EE instructions of the Technical Reference Manual's
  chapter 1 (Processor Instruction Extensions, PIE) and the compiler's LD.QR, ST.QR, and MV.QR, on the eight 128-bit
  QR registers, the 40-bit ACCX, the 320-bit QACC (QACC_H and QACC_L), SAR_BYTE, FFT_BIT_WIDTH, UA_STATE, and the
  8-bit GPIO_OUT and GPIO_IN ports (`XtensaCpu.Pie.cs`). The encodings (`XtensaPie.cs`) come from Espressif's
  toolchain (`tools/gen_xtensa_pie.py`). Using the PIE state with CPENABLE bit 3 clear takes the Coprocessor 3
  Disabled exception (cause 35), and EE.LDF and EE.STF with bit 0 clear take Coprocessor 0 Disabled, as FreeRTOS's
  lazy context switch expects. Each takes one cycle, waits for loaded vectors, products, and the accumulators as on a Feather, and gives the results a Feather ESP32-S3 TFT gave for 4526 cases
  of random operands, shift amounts, addresses, and coinciding registers (`tools/measurements/s3_pie`). ESP-DSP's ESP32-S3 kernels (FFT, FIR, dot products, add and
  multiply) give the results of its ANSI C versions (`tests/XtensaPrograms/esp_dsp`; `tools/build_esp_dsp_program.sh` builds the program, which is not kept in the repository). GAPS.md S3-2 lists what is
  estimated or unverified.
- Not emulated: the debug option's on-chip debug mode (LDDR32.P, SDDR32.P, RFDO, RFDD, breakpoint registers); and the
  performance monitor.

The decoder accepts exactly the encodings that the GNU disassembler for this configuration
(`xtensa-esp32s3-elf-objdump`, binutils from Espressif's toolchain) accepts, and `XtensaDisassembler` gives the same
text. This was compared over every 24-bit and 16-bit encoding when the decoder was written, and for the vector
extension over every 24-bit word of op0 0 and 4 and a million random 32-bit words; the test suite keeps a sample of
them (see `XtensaTests` and `XtensaPieTests`).
