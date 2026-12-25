# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# Shows on the Feather's screen what an OV5640 camera sees. In uBoardSim that is what the computer's own camera sees; click the
# camera to have it see a drawn scene or a picture instead.
import time

import board
import displayio
import espcamera

camera = espcamera.Camera(
    # The camera's D2 to D9, in that order.
    data_pins=[board.A0, board.D12, board.A1, board.D11, board.A2, board.D10, board.A3, board.D9],
    external_clock_pin=board.A4,  # XC
    pixel_clock_pin=board.D6,  # PC
    vsync_pin=board.D5,  # VS
    href_pin=board.A5,  # HS
    reset_pin=board.D13,  # RT
    i2c=board.I2C(),  # SCL and SDA, for the camera's settings
    external_clock_frequency=20_000_000,
    pixel_format=espcamera.PixelFormat.RGB565,
    frame_size=espcamera.FrameSize.HQVGA)  # 240 by 176 pixels
camera.hmirror = True  # the sensor's own pictures are mirrored
print("Found the", camera.sensor_name)

display = board.DISPLAY
display.auto_refresh = False  # the screen is drawn once for each picture
# The camera sends each pixel's high byte first.
colors = displayio.ColorConverter(input_colorspace=displayio.Colorspace.RGB565_SWAPPED)
picture = camera.take(1)
while picture is None:
    picture = camera.take(1)
# The picture is as wide as the screen and higher, so its top and bottom are cut off.
view = displayio.TileGrid(picture, pixel_shader=colors, y=(display.height - camera.height) // 2)
screen = displayio.Group()
screen.append(view)
display.root_group = screen

pictures = 0
start = time.monotonic()
while True:
    picture = camera.take(1)
    if picture is None:
        print("No picture came")
        continue
    view.bitmap = picture
    display.refresh()
    pictures += 1
    if pictures == 20:
        now = time.monotonic()
        print("%.1f pictures a second" % (pictures / (now - start)))
        pictures = 0
        start = now
