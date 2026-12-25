# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# Reads five Adafruit sensor boards and buzzes a vibration motor when something comes close. The boards are chained to the
# Feather with STEMMA QT cables, in any order; a board that is not there is reported and left out. This program and the lib
# folder beside it are what a real Feather's CIRCUITPY drive holds. In uBoardSim, move a sensor's sliders while it runs, and
# watch the Serial Monitor.
import time
import board

import adafruit_drv2605
import adafruit_ltr390
import adafruit_vl53l1x
from adafruit_bme280 import basic as adafruit_bme280
from adafruit_lsm6ds.lsm6dsox import LSM6DSOX
from adafruit_pm25.i2c import PM25_I2C

NEAR_CM = 20

time.sleep(1)  # the air quality sensor does not answer until about a second after power-up

# Every board shares the two wires of one I2C bus, and answers to its own address on it.
i2c = board.STEMMA_I2C()
while not i2c.try_lock():
    pass
addresses = i2c.scan()
i2c.unlock()


def start(name, address, driver):
    """Returns the board's driver, or None if no board answers at its address."""
    if address in addresses:
        print("Found the", name, "at", hex(address))
        return driver(i2c)
    print("No", name, "at", hex(address), "- check its cable")
    return None


weather = start("BME280 weather sensor", 0x77, adafruit_bme280.Adafruit_BME280_I2C)
motion = start("LSM6DSOX motion sensor", 0x6A, LSM6DSOX)
distance = start("VL53L1X distance sensor", 0x29, adafruit_vl53l1x.VL53L1X)
air = start("PMSA003I air quality sensor", 0x12, PM25_I2C)
light = start("LTR-390 light sensor", 0x53, adafruit_ltr390.LTR390)
motor = start("DRV2605L motor driver", 0x5A, adafruit_drv2605.DRV2605)

if motor:
    motor.sequence[0] = adafruit_drv2605.Effect(47)  # a buzz from the motor driver's list of effects
if distance:
    distance.start_ranging()
if light:
    light.lux  # the first reading after power-up is always 0

while True:
    print()

    if weather:
        print("Temperature: %.1f C   Humidity: %.0f %%   Pressure: %.0f hPa"
              % (weather.temperature, weather.relative_humidity, weather.pressure))

    if motion:
        x, y, z = motion.acceleration
        print("Acceleration: %.1f, %.1f, %.1f m/s^2" % (x, y, z))

    if light:
        print("Light: %.0f lux   UV index: %.1f" % (light.lux, light.uvi))

    if air:
        # A real PMSA003I spoils a message now and then. The next one is usually good.
        try:
            dust = air.read()
            print("Dust: PM1.0 %d, PM2.5 %d, PM10 %d ug/m^3" % (dust["pm10 env"], dust["pm25 env"], dust["pm100 env"]))
            print("Particles over 0.3, 0.5, 1.0, 2.5, 5.0, 10 um:",
                  [dust["particles " + size] for size in ("03um", "05um", "10um", "25um", "50um", "100um")])
        except RuntimeError as problem:
            print("Dust: no reading this time -", problem)

    if distance:
        while not distance.data_ready:
            time.sleep(0.01)
        centimeters = distance.distance  # None when nothing is in range
        distance.clear_interrupt()
        if centimeters is None:
            print("Distance: nothing in range")
        else:
            print("Distance: %.1f cm" % centimeters)
            if centimeters < NEAR_CM:
                print("Too close!")
                if motor:
                    motor.play()

    time.sleep(1)
