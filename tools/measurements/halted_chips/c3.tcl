# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
# Prints the counters of an ESP32-C3 before, during, and after a halt (README.md).
source [find interface/esp_usb_jtag.cfg]
source [find target/esp32c3.cfg]
init
halt
foreach line [split [capture {reg}] "\n"] { if {[regexp {(mpc|7e[0-2]|201[678]|dcsr|dpc)} $line]} { echo $line } }
proc rd {a} { return [read_memory $a 32 1] }
proc st {u} { write_memory [expr {0x60023004 + 4*$u}] 32 0x40000000; after 2; return [rd [expr {0x60023044 + 8*$u}]] }
proc tg {} { write_memory 0x6001F00C 32 1; after 2; return [rd 0x6001F004] }
proc rtc {} { write_memory 0x6000800C 32 0x80000000; after 2; return [rd 0x60008010] }
# timer group 0's timer: enable, up, divider 80; its clock
set t0 [rd 0x6001F000]
write_memory 0x6001F000 32 0xC00A0000
# LEDC timer 0: on, divider, 14 bits, APB
set clk [rd 0x600C0010]; write_memory 0x600C0010 32 [expr {$clk | (1<<11)}]
set rst [rd 0x600C0018]; write_memory 0x600C0018 32 [expr {$rst & ~(1<<11)}]
write_memory 0x600190D0 32 0x80000001
write_memory 0x600190A0 32 0x0200640E
proc csr {} { set o {}; foreach r {csr_mpccr mpccr csr2018 csr_pccr_machine} { if {![catch {reg $r} v]} { append o "$v" } }; return $o }
proc all {t} { echo "$t systimer0=[st 0] systimer1=[st 1] timg0=[tg] rtc=[rtc] ledc0=[rd 0x600190A4] csr=[csr]" }
echo "SYSTIMER CONF [rd 0x60023000] DCSR [reg dcsr]"
all "halted 0"; after 200; all "halted 200ms"; after 200; all "halted 400ms"
echo "watchdogs now: timg0 [rd 0x6001F048] rtc [rd 0x60008090] swd [rd 0x600080AC]"
resume; after 300; echo "running swd [rd 0x600080AC]"; halt
all "after 300ms run"
step
all "after step"
reset run
shutdown
