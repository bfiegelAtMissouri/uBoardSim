# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
idf_component_register(SRCS "periph_main.c"
                       PRIV_REQUIRES esp_driver_i2c esp_driver_spi esp_driver_rmt esp_driver_ledc esp_driver_i2s esp_adc
                       INCLUDE_DIRS "")
