# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# Plays a tune on a speaker, then shows on the Feather's screen how loud it is around the microphone. The amplifier (MAX98357A)
# takes digital sound over I2S; the microphone (MP34DT01-M) sends one bit for each clock pulse (PDM). In uBoardSim, the
# computer's own speakers and microphone do the playing and the hearing. Clap, talk, or whistle once the tune is over.
import array
import math
import time

import audiobusio
import audiocore
import board
import displayio
import terminalio
import vectorio
from ulab import numpy as np

# The amplifier's wires.
BIT_CLOCK = board.D9  # BCLK
WORD_SELECT = board.D10  # LRC
SOUND_DATA = board.D11  # DIN

# The microphone's wires.
MICROPHONE_CLOCK = board.A5  # CLK
MICROPHONE_DATA = board.A4  # DAT

VOLUME = 0.3  # from 0 to 1

# Ode to Joy: each note's frequency in hertz, and its length in beats.
C, D, E, F, G = 523, 587, 659, 698, 784
TUNE = ((E, 1), (E, 1), (F, 1), (G, 1), (G, 1), (F, 1), (E, 1), (D, 1),
        (C, 1), (C, 1), (D, 1), (E, 1), (E, 1.5), (D, 0.5), (D, 2))
BEAT = 0.3  # seconds


def play_tune():
    # One turn of a sine wave. Played faster it is a higher note.
    points = 32
    wave = array.array("h", [int(32767 * VOLUME * math.sin(2 * math.pi * i / points)) for i in range(points)])
    speaker = audiobusio.I2SOut(BIT_CLOCK, WORD_SELECT, SOUND_DATA)
    for frequency, beats in TUNE:
        speaker.play(audiocore.RawSample(wave, sample_rate=frequency * points), loop=True)
        time.sleep(beats * BEAT * 0.9)
        speaker.stop()
        time.sleep(beats * BEAT * 0.1)
    speaker.deinit()


# The screen: a line of text above a bar.
WIDTH, HEIGHT = board.DISPLAY.width, board.DISPLAY.height
QUIET, LOUD = 40, 110  # the decibels at the bar's two ends


def color(value):
    palette = displayio.Palette(1)
    palette[0] = value
    return palette


letter_width, letter_height = terminalio.FONT.get_bounding_box()[:2]
text_colors = displayio.Palette(2)
text_colors[1] = 0xFFFFFF
text = displayio.TileGrid(terminalio.FONT.bitmap, pixel_shader=text_colors, width=12, height=1,
                          tile_width=letter_width, tile_height=letter_height)
text_group = displayio.Group(scale=3, x=12, y=16)
text_group.append(text)
frame = vectorio.Rectangle(pixel_shader=color(0x303030), width=WIDTH - 20, height=40, x=10, y=75)
bar = vectorio.Rectangle(pixel_shader=color(0x00C040), width=1, height=40, x=10, y=75)
screen = displayio.Group()
for item in (text_group, frame, bar):
    screen.append(item)


def show(message):
    for place in range(text.width):
        letter = message[place] if place < len(message) else " "
        text[place] = terminalio.FONT.get_glyph(ord(letter)).tile_index


print("Playing")
show("Playing")
board.DISPLAY.root_group = screen
play_tune()

print("Listening")
microphone = audiobusio.PDMIn(MICROPHONE_CLOCK, MICROPHONE_DATA, sample_rate=16000, bit_depth=16)
samples = array.array("H", [0] * 1600)  # a tenth of a second
readings = 0

while True:
    microphone.record(samples, len(samples))
    # The size of the sound is how far the samples stray from their mean. By the microphone's data sheet, 94 dB, a loud
    # shout, is 1/20 of the most it can send.
    size = np.std(np.frombuffer(samples, dtype=np.int16))
    decibels = 33 + 20 * math.log(max(size, 1), 10)
    share = min(max((decibels - QUIET) / (LOUD - QUIET), 0), 1)
    bar.width = max(int(share * frame.width), 1)
    show("%d dB" % decibels)
    readings += 1
    if readings % 10 == 0:
        print("Loudness: %d dB" % decibels)
