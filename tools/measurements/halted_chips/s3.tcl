# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
# Prints the cycle counters and timers of an ESP32-S3 while its cores are halted, after they ran, and after a step (README.md).
source [find interface/esp_usb_jtag.cfg]
source [find target/esp32s3.cfg]
init
proc word {address} { return [read_memory $address 32 1] }
proc unit {u} { write_memory [expr {0x60023004 + 4*$u}] 32 0x40000000; after 2; return [word [expr {0x60023044 + 8*$u}]] }
proc rtc {} { write_memory 0x6000800C 32 0x80000000; after 2; return [word 0x60008010] }
proc count {core} {
    targets esp32s3.cpu$core
    if {[catch {capture {reg ccount force}} v]} { return "none ($v)" }
    return [string trim $v]
}
proc all {title} {
    echo "$title: core 0 [count 0], core 1 [count 1]"
    targets esp32s3.cpu0
    echo "  system timer [unit 0] [unit 1], RTC timer [rtc]"
}
targets esp32s3.cpu0
halt
after 50
echo "SYSTIMER_CONF [word 0x60023000]"
all "halted"
after 200
all "200 ms later"
after 200
all "400 ms later"
resume
after 300
halt
after 50
all "after 300 ms of running"
step
all "after a step"
reset run
shutdown
