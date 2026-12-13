# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
idf_component_register(SRCS "periph_main.c"
                       PRIV_REQUIRES esp_adc mbedtls esp_timer esp_driver_i2c esp_driver_rmt
                       INCLUDE_DIRS "")
