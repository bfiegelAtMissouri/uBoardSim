# Counters of a halted ESP32-C3, ESP32-C6, and ESP32-S3

Which counters go on while a debugger holds the core halted. OpenOCD, from the Arduino esp32 platform's tools, halts a board
over its USB JTAG and reads the counters; no program needs loading, but one built with ESP-IDF or Arduino has to be running, since it
sets SYSTIMER_CONF:

    openocd -s <openocd-esp32>/share/openocd/scripts -f c3.tcl

With both boards plugged in, add `-c "adapter serial <MAC>"` before `-f`. OpenOCD turns the watchdogs off when it halts a chip.

Results (2026-12-22, a XIAO ESP32C3 and an ESP32-C6-DevKitC-1, `measured.txt`): the system timer's two units stand still
(SYSTIMER_CONF 0xF74xxxxx: core 0's stall bits, 28 and 26, are set); mpccr counts on at the CPU's clock; the ESP32-C3's timer
group 0, RTC timer, and LEDC timer 0 run on. The ESP32-C6's timer group read 0 both times, because the script does not turn its
clock on, so it shows nothing.

A Feather ESP32-S3 TFT (2026-12-24, `s3.tcl`, `measured_s3.txt`, running an Arduino sketch): both cores' CCOUNT stands still at a halt,
and a step adds the instruction's cycles; the system timer's units run on, though SYSTIMER_CONF (0xFF800000) has every stall bit set;
and so does the RTC timer.
