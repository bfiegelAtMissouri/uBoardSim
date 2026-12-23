# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
# Prints the counters of an ESP32-C6 before, during, and after a halt (README.md).
source [find interface/esp_usb_jtag.cfg]
source [find target/esp32c6.cfg]
init
halt
proc rd {a} { return [read_memory $a 32 1] }
proc st {u} { write_memory [expr {0x6000A004 + 4*$u}] 32 0x40000000; after 2; return [rd [expr {0x6000A044 + 8*$u}]] }
proc tg {} { write_memory 0x6000800C 32 1; after 2; return [rd 0x60008004] }
foreach line [split [capture {reg}] "\n"] { if {[regexp {(mpc|mcycle|minstret|dcsr)} $line]} { echo $line } }
write_memory 0x60008000 32 0xC00A0000
proc csr {} { set o {}; foreach r {mpccr mcycle csr_mpccr minstret} { if {![catch {reg $r} v]} { append o "[string trim $v] " } }; return $o }
proc all {t} { echo "$t systimer0=[st 0] systimer1=[st 1] timg0=[tg] csr=[csr]" }
echo "SYSTIMER CONF [rd 0x6000A000] DCSR [reg dcsr]"
all "halted 0"; after 200; all "halted 200ms"; after 200; all "halted 400ms"
resume; after 300; halt
all "after 300ms run"
reset run
shutdown
