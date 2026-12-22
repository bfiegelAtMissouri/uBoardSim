# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# Reads five Adafruit sensor boards and buzzes a vibration motor when something comes close. The boards are chained to the
# Feather with STEMMA QT cables. This program and the lib folder beside it are what a real Feather's CIRCUITPY drive holds.
# In uBoardSim, move a sensor's sliders while it runs, and watch the Serial Monitor.
import time
import board

import adafruit_drv2605
import adafruit_ltr390
import adafruit_vl53l1x
from adafruit_bme280 import basic as adafruit_bme280
from adafruit_lsm6ds.lsm6dsox import LSM6DSOX
from adafruit_pm25.i2c import PM25_I2C

NEAR_CM = 20

# Every board shares the two wires of one I2C bus, and answers to its own address on it.
i2c = board.STEMMA_I2C()

weather = adafruit_bme280.Adafruit_BME280_I2C(i2c)  # 0x77
motion = LSM6DSOX(i2c)                              # 0x6A
distance = adafruit_vl53l1x.VL53L1X(i2c)            # 0x29
air = PM25_I2C(i2c)                                 # 0x12
light = adafruit_ltr390.LTR390(i2c)                 # 0x53
motor = adafruit_drv2605.DRV2605(i2c)               # 0x5A

motor.sequence[0] = adafruit_drv2605.Effect(47)  # a buzz from the motor driver's list of effects
distance.start_ranging()

while True:
    print("Temperature: %.1f C   Humidity: %.0f %%   Pressure: %.0f hPa"
          % (weather.temperature, weather.relative_humidity, weather.pressure))

    x, y, z = motion.acceleration
    print("Acceleration: %.1f, %.1f, %.1f m/s^2" % (x, y, z))

    print("Light: %.0f lux   UV index: %.1f" % (light.lux, light.uvi))

    print("Fine dust (PM2.5): %d ug/m^3" % air.read()["pm25 env"])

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
            motor.play()

    print()
    time.sleep(1)
