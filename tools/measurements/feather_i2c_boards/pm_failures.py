# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Counts the PMSA003I's spoiled frames as the load on the 3.3 V supply grows, and times them against the sensor's
updates. Copy to a Feather as code.py, with the boards of the feather-i2c-sensors example attached."""
import time

import board
import busio
import adafruit_drv2605
import adafruit_ltr390
import adafruit_vl53l1x
from adafruit_bme280 import basic as adafruit_bme280
from adafruit_lsm6ds.lsm6dsox import LSM6DSOX

SECONDS = 14
i2c = board.STEMMA_I2C()


def measure(label):
    frame = bytearray(32)
    last = None
    reads = 0
    updates = []
    failures = []
    start = time.monotonic_ns()
    while True:
        now = (time.monotonic_ns() - start) // 1_000_000
        if SECONDS * 1000 <= now:
            break
        while not i2c.try_lock():
            pass
        try:
            i2c.readfrom_into(0x12, frame)
            error = None
        except OSError as problem:
            error = "no answer: " + str(problem)
        finally:
            i2c.unlock()
        reads += 1
        if error is None and sum(frame[:30]) != frame[30] << 8 | frame[31]:
            error = " ".join("%02x" % value for value in frame)
        if error is not None:
            failures.append((now, error))
        elif bytes(frame) != last:
            last = bytes(frame)
            updates.append(now)
        time.sleep(0.005)
    print("%s: %d reads, %d failed, %d updates seen" % (label, reads, len(failures), len(updates)))
    print("  updates at", updates)
    for when, error in failures:
        before = [when - update for update in updates if update <= when]
        after = [update - when for update in updates if update > when]
        print("  failed at %d ms, %s ms after an update, %s ms before the next: %s" % (
            when, min(before) if before else "-", min(after) if after else "-", error))


time.sleep(2)
measure("PM sensor alone")
environment = adafruit_bme280.Adafruit_BME280_I2C(i2c)
environment.mode = adafruit_bme280.MODE_NORMAL
motion = LSM6DSOX(i2c)
distance = adafruit_vl53l1x.VL53L1X(i2c)
distance.start_ranging()
light = adafruit_ltr390.LTR390(i2c)
measure("all sensors measuring")
motor = adafruit_drv2605.DRV2605(i2c)
motor.mode = adafruit_drv2605.MODE_REALTIME
motor.realtime_value = 127
measure("all sensors measuring, motor running")
motor.realtime_value = 0
measure("motor stopped")
print("done")
