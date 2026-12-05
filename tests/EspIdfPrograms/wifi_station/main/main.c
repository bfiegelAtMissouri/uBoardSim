// A Wi-Fi station for the simulator's tests: joins a network, scans for it, and serves TCP port 7, answering each
// line in capitals.
#include <ctype.h>
#include <stdio.h>
#include <string.h>
#include "esp_event.h"
#include "esp_netif.h"
#include "esp_wifi.h"
#include "freertos/FreeRTOS.h"
#include "freertos/event_groups.h"
#include "lwip/sockets.h"
#include "nvs_flash.h"

static EventGroupHandle_t events;
#define GOT_ADDRESS BIT0

static void on_event(void *argument, esp_event_base_t base, int32_t id, void *data)
{
    if (WIFI_EVENT == base && WIFI_EVENT_STA_START == id) esp_wifi_connect();
    else if (WIFI_EVENT == base && WIFI_EVENT_STA_CONNECTED == id) printf("joined\n");
    else if (WIFI_EVENT == base && WIFI_EVENT_STA_DISCONNECTED == id)
        printf("left, reason %d\n", ((wifi_event_sta_disconnected_t *)data)->reason);
    else if (IP_EVENT == base && IP_EVENT_STA_GOT_IP == id)
    {
        ip_event_got_ip_t *got = data;
        printf("address " IPSTR "\n", IP2STR(&got->ip_info.ip));
        xEventGroupSetBits(events, GOT_ADDRESS);
    }
}

void app_main(void)
{
    nvs_flash_init();
    events = xEventGroupCreate();
    esp_netif_init();
    esp_event_loop_create_default();
    esp_netif_create_default_wifi_sta();
    wifi_init_config_t init = WIFI_INIT_CONFIG_DEFAULT();
    esp_wifi_init(&init);
    esp_event_handler_instance_register(WIFI_EVENT, ESP_EVENT_ANY_ID, on_event, NULL, NULL);
    esp_event_handler_instance_register(IP_EVENT, IP_EVENT_STA_GOT_IP, on_event, NULL, NULL);
    wifi_config_t config = { 0 };
    strcpy((char *)config.sta.ssid, "ClassroomNet");
    strcpy((char *)config.sta.password, "secret123");
    esp_wifi_set_mode(WIFI_MODE_STA);
    esp_wifi_set_config(WIFI_IF_STA, &config);
    esp_wifi_start();
    xEventGroupWaitBits(events, GOT_ADDRESS, pdFALSE, pdTRUE, portMAX_DELAY);

    wifi_ap_record_t record;
    if (ESP_OK == esp_wifi_sta_get_ap_info(&record)) printf("network %s channel %d\n", record.ssid, record.primary);

    int listener = socket(AF_INET, SOCK_STREAM, 0);
    struct sockaddr_in where = { .sin_family = AF_INET, .sin_port = htons(7), .sin_addr.s_addr = htonl(INADDR_ANY) };
    bind(listener, (struct sockaddr *)&where, sizeof where);
    listen(listener, 1);
    printf("listening\n");
    while (1)
    {
        int client = accept(listener, NULL, NULL);
        char line[64];
        int count = recv(client, line, sizeof line, 0);
        for (int i = 0; count > i; ++i) line[i] = toupper((unsigned char)line[i]);
        if (0 < count) send(client, line, count, 0);
        close(client);
        printf("answered\n");
    }
}
