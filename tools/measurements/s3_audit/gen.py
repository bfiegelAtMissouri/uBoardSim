# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Writes RegisterAudit.ino, which reads an ESP32-S3's registers: python3 gen.py HEADERS FOLDER
# HEADERS is ESP-IDF's soc/esp32s3/register/soc. Only registers that the headers name are read, and none whose read does
# something (the FIFOs).
import pathlib, re, sys

headers, folder = map(pathlib.Path, sys.argv[1:3])
bases = {m[1]: int(m[2], 16) for m in re.finditer(r"#define\s+DR_REG_(\w+)_BASE\s+(0x[0-9a-fA-F]+)", (headers / "reg_base.h").read_text())}


def offsets(header):
    text = (headers / header).read_text()
    return sorted({int(m[1], 16) for m in re.finditer(r"#define\s+\w+(?:\(i\))?\s+\(\w*BASE\w*\s*(?:\(i\))?\s*\+\s*(0x[0-9a-fA-F]+)\)", text)})


def block(name, header, base, module=None, skip=()):
    found = [o for o in offsets(header) if o not in skip and 0 == o % 4]
    assert found, name
    return name, bases[base], module, found


# The peripherals that a program finds as the start-up code left them.
blocks = [
    block("RTC_CNTL", "rtc_cntl_reg.h", "RTCCNTL"),
    block("RTC_IO", "rtc_io_reg.h", "RTCIO"),
    block("SENS", "sens_reg.h", "SENS"),
    block("SYSTEM", "system_reg.h", "SYSTEM"),
    block("SYSCON", "syscon_reg.h", "SYSCON"),
    block("EXTMEM", "extmem_reg.h", "EXTMEM"),
    block("INTERRUPT", "interrupt_core0_reg.h", "INTERRUPT"),
    block("GPIO", "gpio_reg.h", "GPIO"),
    block("GPIO_SD", "gpio_sd_reg.h", "GPIO_SD"),
    block("SYSTIMER", "systimer_reg.h", "SYSTIMER"),
    block("TIMG0", "timer_group_reg.h", "TIMERGROUP0"),
    block("TIMG1", "timer_group_reg.h", "TIMERGROUP1"),
    block("SPI0", "spi_mem_reg.h", "SPI0"),
    block("SPI1", "spi_mem_reg.h", "SPI1"),
    block("USB_SERIAL_JTAG", "usb_serial_jtag_reg.h", "USB_SERIAL_JTAG", skip=(0,)),
    # Those that the sketch enables and resets first.
    block("UART1", "uart_reg.h", "UART1", "UART1", (0,)),
    block("UART2", "uart_reg.h", "UART2", "UART2", (0,)),
    block("LEDC", "ledc_reg.h", "LEDC", "LEDC"),
    block("PCNT", "pcnt_reg.h", "PCNT", "PCNT"),
    block("RMT", "rmt_reg.h", "RMT", "RMT", range(0, 0x20)),
    block("I2C0", "i2c_reg.h", "I2C_EXT", "I2C0", (0x1C,)),
    block("I2S0", "i2s_reg.h", "I2S", "I2S0"),
    block("SPI2", "spi_reg.h", "SPI2", "SPI2"),
    block("MCPWM0", "mcpwm_reg.h", "PWM0", "PWM0"),
    block("UHCI0", "uhci_reg.h", "UHCI0", "UHCI0"),
    block("GDMA", "gdma_reg.h", "GDMA", "GDMA"),
    block("LCD_CAM", "lcd_cam_reg.h", "LCD_CAM", "LCD_CAM"),
    block("APB_SARADC", "apb_saradc_reg.h", "APB_SARADC", "SARADC"),
]

lists = "".join(f"static const uint16_t at_{name}[] = {{{', '.join(hex(o) for o in found)}}};\n" for name, _, _, found in blocks)
rows = "".join(f'  {{"{name}", {base:#x}, {"PERIPH_" + module + "_MODULE" if module else "NONE"}, at_{name}, sizeof at_{name} / 2}},\n'
               for name, base, module, found in blocks)
sketch = '''// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// Prints an ESP32-S3's registers: the system's as an Arduino sketch finds them, and the peripherals' after their reset.
// Written by gen.py from ESP-IDF's register headers.
#include <Arduino.h>
#include <esp_private/periph_ctrl.h>

static const periph_module_t NONE = PERIPH_MODULE_MAX;
''' + lists + '''
struct Block { const char *name; uint32_t base; periph_module_t module; const uint16_t *at; int count; };
static const Block blocks[] = {
''' + rows + '''};
static uint32_t values[''' + str(sum(len(b[3]) for b in blocks)) + '''];

void setup() {
  uint32_t *value = values;
  for (const Block &block : blocks) {
    if (NONE != block.module) {
      periph_module_enable(block.module);
      periph_module_reset(block.module);
    }
    for (int i = 0; block.count > i; ++i) *value++ = REG_READ(block.base + block.at[i]);
  }
  Serial.begin(115200);
}

void loop() {
  delay(2000);
  Serial.println("RegisterAudit");
  const uint32_t *value = values;
  for (const Block &block : blocks) {
    Serial.printf("%s %08lx\\n", block.name, (unsigned long)block.base);
    for (int i = 0; block.count > i; ++i) {
      Serial.printf("%s%03x:%08lx", 0 == i % 8 ? 0 == i ? "" : "\\n" : " ", block.at[i], (unsigned long)*value++);
      if (7 == i % 8) delay(1);
    }
    Serial.println();
  }
  Serial.println("end");
}
'''
folder = folder / "RegisterAudit"
folder.mkdir(parents=True, exist_ok=True)
(folder / "RegisterAudit.ino").write_text(sketch)
print(sum(len(b[3]) for b in blocks), "registers")
