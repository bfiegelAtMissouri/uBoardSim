// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The MCPWM and I2S outputs of an ESP32-S3 on its pins, timed by MCPWM unit 1's capture channels through the same pins, for
// the Adafruit Feather ESP32-S3 TFT with nothing on D9, D10, and D11. Built with the Arduino-ESP32 core. It prints its results
// every 5 seconds.
#include <driver/i2s_std.h>
#include <driver/mcpwm_cap.h>
#include <driver/mcpwm_prelude.h>
#include <esp_rom_gpio.h>
#include <soc/gpio_sig_map.h>

static const int Pins[3] = {9, 10, 11};
static const int Capacity = 600;

struct Edge {
  uint32_t at;
  uint8_t pin;
  uint8_t level;
};
struct Motor {
  mcpwm_timer_handle_t timer;
  mcpwm_oper_handle_t oper;
  mcpwm_cmpr_handle_t comparator;
  mcpwm_gen_handle_t generators[2];
};

static volatile int edgeCount;
static Edge edges[Capacity];
static mcpwm_cap_channel_handle_t captures[3];

static bool IRAM_ATTR OnEdge(mcpwm_cap_channel_handle_t, const mcpwm_capture_event_data_t *data, void *pin) {
  int n = edgeCount;
  if (Capacity > n) {
    edges[n] = {data->cap_value, (uint8_t)(intptr_t)pin, (uint8_t)(MCPWM_CAP_EDGE_POS == data->cap_edge)};
    edgeCount = n + 1;
  }
  return false;
}

static void SetUpCapture() {
  mcpwm_cap_timer_handle_t timer;
  mcpwm_capture_timer_config_t timerConfig = {};
  timerConfig.group_id = 1;
  timerConfig.clk_src = MCPWM_CAPTURE_CLK_SRC_DEFAULT;
  ESP_ERROR_CHECK(mcpwm_new_capture_timer(&timerConfig, &timer));
  for (int n = 0; 3 > n; ++n) {
    mcpwm_capture_channel_config_t config = {};
    config.gpio_num = Pins[n];
    config.prescale = 1;
    config.flags.pos_edge = true;
    config.flags.neg_edge = true;
    ESP_ERROR_CHECK(mcpwm_new_capture_channel(timer, &config, &captures[n]));
    mcpwm_capture_event_callbacks_t callbacks = {};
    callbacks.on_cap = OnEdge;
    ESP_ERROR_CHECK(mcpwm_capture_channel_register_event_callbacks(captures[n], &callbacks, (void *)(intptr_t)n));
    ESP_ERROR_CHECK(mcpwm_capture_channel_enable(captures[n]));
  }
  ESP_ERROR_CHECK(mcpwm_capture_timer_enable(timer));
  ESP_ERROR_CHECK(mcpwm_capture_timer_start(timer));
}

static void Listen() {
  for (int n = 0; 3 > n; ++n) {
    gpio_input_enable((gpio_num_t)Pins[n]);
    esp_rom_gpio_connect_in_signal(Pins[n], PWM1_CAP0_IN_IDX + n, false);
  }
}

static void Record(int milliseconds) {
  edgeCount = 0;
  delay(milliseconds);
}

static int CompareEdges(const void *a, const void *b) {
  int32_t between = (int32_t)(((const Edge *)a)->at - ((const Edge *)b)->at);
  return 0 > between ? -1 : 0 < between ? 1 : ((const Edge *)a)->pin - ((const Edge *)b)->pin;
}

// Edges in time order, as 80 MHz ticks after the first one: + rising, - falling.
static void PrintEdges(const char *title, int count) {
  int recorded = edgeCount;
  qsort(edges, recorded, sizeof(Edge), CompareEdges);
  Serial.printf("%s:", title);
  for (int i = 0; recorded > i && count > i; ++i)
    Serial.printf(" %c%c%lu", 'A' + edges[i].pin, edges[i].level ? '+' : '-', (unsigned long)(edges[i].at - edges[0].at));
  Serial.println();
}

static Motor NewMotor(mcpwm_timer_count_mode_t mode, uint32_t period, uint32_t compare, int pinA, int pinB) {
  Motor motor = {};
  mcpwm_timer_config_t timerConfig = {};
  timerConfig.group_id = 0;
  timerConfig.clk_src = MCPWM_TIMER_CLK_SRC_DEFAULT;
  timerConfig.resolution_hz = 10000000;
  timerConfig.count_mode = mode;
  timerConfig.period_ticks = period;
  timerConfig.flags.update_period_on_empty = true;
  ESP_ERROR_CHECK(mcpwm_new_timer(&timerConfig, &motor.timer));
  mcpwm_operator_config_t operatorConfig = {};
  operatorConfig.group_id = 0;
  ESP_ERROR_CHECK(mcpwm_new_operator(&operatorConfig, &motor.oper));
  ESP_ERROR_CHECK(mcpwm_operator_connect_timer(motor.oper, motor.timer));
  mcpwm_comparator_config_t comparatorConfig = {};
  comparatorConfig.flags.update_cmp_on_tez = true;
  ESP_ERROR_CHECK(mcpwm_new_comparator(motor.oper, &comparatorConfig, &motor.comparator));
  ESP_ERROR_CHECK(mcpwm_comparator_set_compare_value(motor.comparator, compare));
  int pins[2] = {pinA, pinB};
  for (int n = 0; 2 > n; ++n) {
    if (0 > pins[n]) continue;
    mcpwm_generator_config_t generatorConfig = {};
    generatorConfig.gen_gpio_num = pins[n];
    ESP_ERROR_CHECK(mcpwm_new_generator(motor.oper, &generatorConfig, &motor.generators[n]));
  }
  Listen();
  return motor;
}

static void Start(Motor &motor) {
  ESP_ERROR_CHECK(mcpwm_timer_enable(motor.timer));
  ESP_ERROR_CHECK(mcpwm_timer_start_stop(motor.timer, MCPWM_TIMER_START_NO_STOP));
}

static void Finish(Motor &motor) {
  ESP_ERROR_CHECK(mcpwm_timer_start_stop(motor.timer, MCPWM_TIMER_STOP_EMPTY));
  delay(2);
  ESP_ERROR_CHECK(mcpwm_timer_disable(motor.timer));
  for (auto generator : motor.generators)
    if (generator) ESP_ERROR_CHECK(mcpwm_del_generator(generator));
  ESP_ERROR_CHECK(mcpwm_del_comparator(motor.comparator));
  ESP_ERROR_CHECK(mcpwm_del_operator(motor.oper));
  ESP_ERROR_CHECK(mcpwm_del_timer(motor.timer));
}

static void OnTimer(mcpwm_gen_handle_t generator, mcpwm_timer_event_t event, mcpwm_generator_action_t action) {
  ESP_ERROR_CHECK(mcpwm_generator_set_action_on_timer_event(generator, MCPWM_GEN_TIMER_EVENT_ACTION(MCPWM_TIMER_DIRECTION_UP, event, action)));
}

static void OnCompare(Motor &motor, int n, mcpwm_timer_direction_t direction, mcpwm_generator_action_t action) {
  ESP_ERROR_CHECK(mcpwm_generator_set_action_on_compare_event(motor.generators[n],
    MCPWM_GEN_COMPARE_EVENT_ACTION(direction, motor.comparator, action)));
}

// 5 kHz counting up: A high from zero to the comparator, B toggling at each period's end.
static void EdgeAligned() {
  Motor motor = NewMotor(MCPWM_TIMER_COUNT_MODE_UP, 2000, 500, Pins[0], Pins[1]);
  OnTimer(motor.generators[0], MCPWM_TIMER_EVENT_EMPTY, MCPWM_GEN_ACTION_HIGH);
  OnCompare(motor, 0, MCPWM_TIMER_DIRECTION_UP, MCPWM_GEN_ACTION_LOW);
  OnTimer(motor.generators[1], MCPWM_TIMER_EVENT_FULL, MCPWM_GEN_ACTION_TOGGLE);
  // The first edges after the start, from a capture that software triggers.
  edgeCount = 0;
  ESP_ERROR_CHECK(mcpwm_timer_enable(motor.timer));
  noInterrupts();
  mcpwm_capture_channel_trigger_soft_catch(captures[2]);
  mcpwm_timer_start_stop(motor.timer, MCPWM_TIMER_START_NO_STOP);
  interrupts();
  delay(2);
  int first = 0;
  while (edgeCount > first && 0 != edges[first].pin) ++first;
  Serial.printf("first edge of A: %s, %s the first half period\n", edges[first].level ? "rising" : "falling",
    8000 > edges[first].at - edges[0].at ? "within" : "after");
  delay(2);
  Record(2);
  PrintEdges("up, 25%, and B toggling", 10);
  // A new compare value waits for zero, a new period too.
  mcpwm_comparator_set_compare_value(motor.comparator, 1500);
  mcpwm_timer_set_period(motor.timer, 4000);
  delay(2);
  Record(3);
  PrintEdges("compare 1500, period 4000", 6);
  for (int level : {1, 0}) {
    mcpwm_generator_set_force_level(motor.generators[0], level, true);
    delay(1);
    Record(2);
    int changes = 0;
    for (int i = 0; edgeCount > i; ++i) changes += 0 == edges[i].pin;
    Serial.printf("held %d: reads %d, %d edges\n", level, digitalRead(Pins[0]), changes);
  }
  mcpwm_generator_set_force_level(motor.generators[0], -1, true);
  delay(1);
  Record(3);
  PrintEdges("released", 6);
  Finish(motor);
}

// 10 kHz counting up and down: a half bridge's two outputs with 2 us and 3 us of dead time.
static void HalfBridge() {
  Motor motor = NewMotor(MCPWM_TIMER_COUNT_MODE_UP_DOWN, 1000, 200, Pins[0], Pins[1]);
  OnCompare(motor, 0, MCPWM_TIMER_DIRECTION_UP, MCPWM_GEN_ACTION_HIGH);
  OnCompare(motor, 0, MCPWM_TIMER_DIRECTION_DOWN, MCPWM_GEN_ACTION_LOW);
  mcpwm_dead_time_config_t rising = {};
  rising.posedge_delay_ticks = 20;
  ESP_ERROR_CHECK(mcpwm_generator_set_dead_time(motor.generators[0], motor.generators[0], &rising));
  mcpwm_dead_time_config_t falling = {};
  falling.negedge_delay_ticks = 30;
  falling.flags.invert_output = true;
  ESP_ERROR_CHECK(mcpwm_generator_set_dead_time(motor.generators[0], motor.generators[1], &falling));
  Start(motor);
  delay(2);
  Record(1);
  PrintEdges("half bridge", 9);
  Finish(motor);
}

// Two timers at 5 kHz, the second set to a quarter period by the first one's zero.
static void InPhase() {
  Motor leader = NewMotor(MCPWM_TIMER_COUNT_MODE_UP, 2000, 1000, Pins[0], -1);
  Motor follower = NewMotor(MCPWM_TIMER_COUNT_MODE_UP, 2000, 1000, Pins[1], -1);
  for (Motor *motor : {&leader, &follower}) {
    OnTimer(motor->generators[0], MCPWM_TIMER_EVENT_EMPTY, MCPWM_GEN_ACTION_HIGH);
    OnCompare(*motor, 0, MCPWM_TIMER_DIRECTION_UP, MCPWM_GEN_ACTION_LOW);
  }
  mcpwm_sync_handle_t zero;
  mcpwm_timer_sync_src_config_t sourceConfig = {};
  sourceConfig.timer_event = MCPWM_TIMER_EVENT_EMPTY;
  ESP_ERROR_CHECK(mcpwm_new_timer_sync_src(leader.timer, &sourceConfig, &zero));
  mcpwm_timer_sync_phase_config_t phase = {};
  phase.sync_src = zero;
  phase.count_value = 500;
  phase.direction = MCPWM_TIMER_DIRECTION_UP;
  ESP_ERROR_CHECK(mcpwm_timer_set_phase_on_sync(follower.timer, &phase));
  Start(leader);
  Start(follower);
  delay(2);
  Record(2);
  PrintEdges("in phase", 9);
  ESP_ERROR_CHECK(mcpwm_del_sync_src(zero));
  Finish(leader);
  Finish(follower);
}

// 16-bit stereo at 600 frames a second, the slowest clock, sent and read back on D11: BCK on D9 and WS on D10. The levels of WS
// and the data at each rising edge of BCK.
static void Sound(const char *title, i2s_std_slot_config_t slots) {
  i2s_chan_handle_t sender, receiver;
  i2s_chan_config_t config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  config.dma_frame_num = 16;
  config.dma_desc_num = 4;
  ESP_ERROR_CHECK(i2s_new_channel(&config, &sender, &receiver));
  i2s_std_config_t standard = {};
  standard.clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(600);
  standard.clk_cfg.mclk_multiple = I2S_MCLK_MULTIPLE_1152;
  standard.slot_cfg = slots;
  standard.gpio_cfg.mclk = I2S_GPIO_UNUSED;
  standard.gpio_cfg.bclk = (gpio_num_t)Pins[0];
  standard.gpio_cfg.ws = (gpio_num_t)Pins[1];
  standard.gpio_cfg.dout = (gpio_num_t)Pins[2];
  standard.gpio_cfg.din = (gpio_num_t)Pins[2];
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(sender, &standard));
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(receiver, &standard));
  Listen();
  static uint16_t samples[32];
  for (int i = 0; 32 > i; i += 2) {
    samples[i] = 0x8421;
    samples[i + 1] = 0xF00D;
  }
  size_t moved;
  for (int i = 0; 4 > i; ++i) i2s_channel_preload_data(sender, samples, sizeof samples, &moved);
  ESP_ERROR_CHECK(i2s_channel_enable(receiver));
  ESP_ERROR_CHECK(i2s_channel_enable(sender));
  static uint16_t heard[96];
  int got = 0;
  for (int i = 0; 6 > i; ++i) {
    i2s_channel_write(sender, samples, sizeof samples, &moved, 100);
    if (3 <= i) {
      i2s_channel_read(receiver, heard + got, sizeof samples, &moved, 100);
      got += moved / 2;
    }
    if (2 == i) edgeCount = 0;
  }
  while (Capacity > edgeCount) {
    i2s_channel_write(sender, samples, sizeof samples, &moved, 100);
  }
  qsort(edges, Capacity, sizeof(Edge), CompareEdges);
  // From the first falling edge of WS (or, where that is, the first rising one, which starts a frame in this format).
  int level[3] = {0, 0, 0}, clocks = -1;
  uint32_t fallAt = 0, firstRise = 0, lastRise = 0;
  int rises = 0, worst = 0;
  String word, data;
  bool leftHigh = slots.ws_pol;
  for (int i = 0; Capacity > i; ++i) {
    const Edge &edge = edges[i];
    level[edge.pin] = edge.level;
    if (0 == edge.pin && edge.level) {
      if (0 == rises) firstRise = edge.at;
      lastRise = edge.at;
      ++rises;
      if (0 <= clocks && 40 > clocks) {
        word += level[1];
        data += level[2];
        ++clocks;
      }
    } else if (0 == edge.pin) {
      fallAt = edge.at;
    } else {
      int apart = abs((int)(edge.at - fallAt));
      if (0 != fallAt && 1000 > apart && worst < apart) worst = apart;
      if (1 == edge.pin && leftHigh == edge.level && 0 > clocks) clocks = 0;
    }
  }
  Serial.printf("%s: %.1f ticks a clock, WS and data within %d ticks of the falling edge\n", title,
    (double)(lastRise - firstRise) / (rises - 1), 8 * ((worst + 7) / 8));
  Serial.println("  WS   " + word);
  Serial.println("  data " + data);
  Serial.print("  heard");
  for (int i = 0; 6 > i; ++i) Serial.printf(" %04x", heard[64 + i]);
  Serial.println();
  i2s_channel_disable(sender);
  i2s_channel_disable(receiver);
  i2s_del_channel(sender);
  i2s_del_channel(receiver);
}

void setup() {
  Serial.begin(115200);
  SetUpCapture();
}

void loop() {
  delay(3000);
  Serial.println("MotorAndSound");
  EdgeAligned();
  HalfBridge();
  InPhase();
  Sound("Philips", (i2s_std_slot_config_t)I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  Sound("MSB", (i2s_std_slot_config_t)I2S_STD_MSB_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  Sound("PCM", (i2s_std_slot_config_t)I2S_STD_PCM_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  Serial.println("end");
}
