# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# How long Adafruit's libraries take with each I2C board on a Feather, in milliseconds: starting it, and ten readings (the
# least, the median, and the most). Run on a Feather with the boards on its STEMMA QT socket, and in uBoardSim.
import time
import board
import adafruit_drv2605
import adafruit_ltr390
import adafruit_vl53l1x
from adafruit_bme280 import basic as adafruit_bme280
from adafruit_lsm6ds.lsm6dsox import LSM6DSOX
from adafruit_pm25.i2c import PM25_I2C

i2c = board.STEMMA_I2C()


def ms(action):
    begin = time.monotonic_ns()
    result = action()
    return (time.monotonic_ns() - begin) / 1e6, result


def readings(name, action):
    taken = sorted(ms(action)[0] for _ in range(10))
    print("%-22s %8.2f %8.2f %8.2f" % (name, taken[0], taken[5], taken[9]))


def scan():
    i2c.try_lock()
    found = i2c.scan()
    i2c.unlock()
    return found


def distance():
    while not tof.data_ready:
        pass
    value = tof.distance
    tof.clear_interrupt()
    return value


readings("scan", scan)
taken, bme = ms(lambda: adafruit_bme280.Adafruit_BME280_I2C(i2c))
print("%-22s %8.2f" % ("start BME280", taken))
taken, imu = ms(lambda: LSM6DSOX(i2c))
print("%-22s %8.2f" % ("start LSM6DSOX", taken))
taken, tof = ms(lambda: adafruit_vl53l1x.VL53L1X(i2c))
print("%-22s %8.2f" % ("start VL53L1X", taken))
taken, ltr = ms(lambda: adafruit_ltr390.LTR390(i2c))
print("%-22s %8.2f" % ("start LTR390", taken))
taken, drv = ms(lambda: adafruit_drv2605.DRV2605(i2c))
print("%-22s %8.2f" % ("start DRV2605", taken))
readings("BME280 temperature", lambda: bme.temperature)
readings("BME280 humidity", lambda: bme.relative_humidity)
readings("LSM6DSOX acceleration", lambda: imu.acceleration)
readings("LSM6DSOX gyro", lambda: imu.gyro)
tof.start_ranging()
readings("VL53L1X distance", distance)
print("VL53L1X mode %s budget %s" % (tof.distance_mode, tof.timing_budget))
readings("LTR390 light", lambda: ltr.light)
readings("LTR390 lux", lambda: ltr.lux)
readings("LTR390 uvi", lambda: ltr.uvi)
if 0x12 in scan():
    taken, air = ms(lambda: PM25_I2C(i2c))
    print("%-22s %8.2f" % ("start PMSA003I", taken))
    # The library raises RuntimeError for a frame whose checksum is wrong: how often, at three rates, and how the frame looks.
    for pause in (0, 0.1, 1):
        wrong, worst, begin = [], 0, time.monotonic()
        tries = 8 if 1 == pause else 60
        for n in range(tries):
            try:
                worst = max(worst, ms(air.read)[0])
            except RuntimeError as problem:
                wrong.append("%.2f" % (time.monotonic() - begin))
                if 1 == len(wrong):
                    print("PMSA003I wrong frame:", problem, " ".join("%02x" % b for b in air._buffer))
            time.sleep(pause)
        print("PMSA003I every %.1f s: %d of %d wrong, at s: %s; longest read %.2f ms" % (pause, len(wrong), tries, " ".join(wrong[:12]), worst))
readings("DRV2605 sequence", lambda: drv.sequence[0])
# The distance sensor's own time: from the start to the first distance, and from each to the next.
tof.stop_ranging()
tof.clear_interrupt()
print("VL53L1X oscillator %d, intermeasurement period %d" % (int.from_bytes(tof._read_register(0x00DE, 2), "big") & 0x3FF,
                                                             int.from_bytes(tof._read_register(0x006C, 4), "big")))
for mode, budget in ((2, 50), (2, 100), (2, 200), (1, 20), (1, 50)):
    tof.distance_mode = mode
    tof.timing_budget = budget
    times = [time.monotonic_ns()]
    tof.start_ranging()
    for _ in range(5):
        while not tof.data_ready:
            pass
        times.append(time.monotonic_ns())
        tof.clear_interrupt()
    tof.stop_ranging()
    print("VL53L1X mode", mode, "budget", budget, "ms:", " ".join("%.1f" % ((b - a) / 1e6) for a, b in zip(times, times[1:])))


# The processor: Python that uses no board.
def count():
    n = 0
    while n < 5000:
        n += 1


def floats():
    x = 1.0
    for _ in range(1000):
        x = x * 1.0001 + 0.5


readings("5000 loop passes", count)
readings("1000 float steps", floats)
readings("format 100 numbers", lambda: ["%.2f" % (i / 7) for i in range(100)])
print("== end")
