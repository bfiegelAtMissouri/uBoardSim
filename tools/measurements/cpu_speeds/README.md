# An ESP32-S3's CPU speeds

`tests/Sketches/CpuSpeeds` selects each CPU frequency with `setCpuFrequencyMhz` and prints the cycles counted across
`delay(50)` and `delayMicroseconds(1000)`, the time of 20000 passes of a loop that stores to a volatile variable, the APB
frequency, and two of SYSTEM's registers. The simulator gives the same but for the loop, whose pass takes 5 cycles on the
chip and 3 in the simulator.
