# Install

Both apps come as one zip for each kind of computer. Nothing else has to be installed.

1. Open the [releases page](https://github.com/bfiegelAtMissouri/uBoardSim/releases) and choose the newest release at the top.
2. Under **Assets**, download the zip for your computer from the table below.
3. Unzip it. Do not run the app from inside the zip.
4. Start the app, and see your system's section if the computer objects.

| Computer | uBoardSim | uCSim |
|:--|:--|:--|
| Windows | `uBoardSim-...-win-x64.zip` | `uCSim-...-win-x64.zip` |
| Mac, M1 or later | `uBoardSim-...-osx-arm64.zip` | `uCSim-...-osx-arm64.zip` |
| Mac, Intel | `uBoardSim-...-osx-x64.zip` | `uCSim-...-osx-x64.zip` |
| Linux | `uBoardSim-...-linux-x64.zip` | `uCSim-...-linux-x64.zip` |

## Windows

Right-click the zip and choose **Extract All**, then run `uBoardSim.exe`. Keep the files of the folder together.

Windows may show "Windows protected your PC", because the app is not signed by a known publisher. Choose **More info**, then
**Run anyway**. It asks only once.

## Mac

Double-click the zip and drag the app to Applications. The first time you open it, macOS refuses. Open **System Settings > Privacy &
Security**, scroll down to the message about the app, choose **Open Anyway**, and confirm.

Not sure which Mac you have? Choose **Apple menu > About This Mac**. A chip named M1 or higher takes the arm64 zip.

## Linux

Unzip it and run `./uBoardSim` or `./uCSim`.

## In the browser

[uBoardSim](https://bfiegelatmissouri.github.io/uBoardSim/uboardsim/) and [uCSim](https://bfiegelatmissouri.github.io/uBoardSim/ucsim/) also run in
the browser, with nothing to download. That is the easiest way to use them on a Chromebook, or uCSim on a tablet.

> [!NOTE]
> The browser version of uBoardSim is slower, and it has no Bluetooth, no servers that other programs can reach, and no debugging from VS Code.
> The Feather's lab example needs the desktop app.

## The first run of some boards

Real boards have a small program built into the chip, the boot ROM, and uBoardSim runs the same one. It downloads what it may
download once, so be online the first time you use:

- **A Feather or a Nano ESP32.** Run the design, and the download starts by itself.
- **A XIAO ESP32C3 or a Pico 2.** Open the board's window in the **Boards** menu, press its download button, and then use the board
  in designs too.
- **A Pico.** Raspberry Pi does not offer its boot ROM as a file uBoardSim can use directly. The Pico's window in the **Boards** menu
  says how to get one, and asks for it.

An Arduino Uno, Mega, Nano, or Nano Every needs no download.

## Updating

Download the new release and unzip it to a new folder. Your designs, your parts, and the example programs are kept elsewhere and stay.
