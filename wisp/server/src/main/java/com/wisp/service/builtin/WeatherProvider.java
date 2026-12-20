package com.wisp.service.builtin;

import com.fasterxml.jackson.annotation.JsonProperty;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Service;
import org.springframework.web.client.RestClient;

import java.util.List;
import java.util.Locale;

/**
 * Weather for the built-in test bot, backed by the free Open-Meteo APIs
 * (geocoding + forecast, no API key required). Returns a Russian-language summary,
 * or {@code null} when the provider cannot be reached so the caller can show a
 * clear fallback instead of a broken message.
 */
@Service
public class WeatherProvider {

    private static final Logger log = LoggerFactory.getLogger(WeatherProvider.class);

    private final RestClient restClient;

    public WeatherProvider() {
        SimpleClientHttpRequestFactory factory = new SimpleClientHttpRequestFactory();
        factory.setConnectTimeout(4000);
        factory.setReadTimeout(4000);
        this.restClient = RestClient.builder().requestFactory(factory).build();
    }

    /** Current weather summary for {@code city}, or null when unavailable. */
    public String current(String city) {
        try {
            double[] geo = geocode(city);
            if (geo == null) {
                return null;
            }
            return forecast(geo[0], geo[1], city);
        } catch (Exception e) {
            log.warn("Weather provider failed for city {}: {}", city, e.getMessage());
            return null;
        }
    }

    private double[] geocode(String city) {
        GeocodeResponse response = restClient.get()
                .uri("https://geocoding-api.open-meteo.com/v1/search?name={name}&count=1&language=ru&format=json",
                        city)
                .retrieve()
                .body(GeocodeResponse.class);
        if (response == null || response.results() == null || response.results().isEmpty()) {
            return null;
        }
        GeocodeResult result = response.results().get(0);
        return new double[]{result.latitude(), result.longitude()};
    }

    private String forecast(double latitude, double longitude, String city) {
        ForecastResponse response = restClient.get()
                .uri("https://api.open-meteo.com/v1/forecast"
                                + "?latitude={lat}&longitude={lon}"
                                + "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m"
                                + "&timezone=auto",
                        latitude, longitude)
                .retrieve()
                .body(ForecastResponse.class);
        if (response == null || response.current() == null) {
            return null;
        }
        Current current = response.current();
        return "Погода в " + city + ": " + describe(current.weatherCode())
                + ", " + num(current.temperature2m()) + "°C (ощущается как " + num(current.apparent()) + "°C)"
                + ", влажность " + current.humidity() + "%"
                + ", ветер " + num(current.windSpeed()) + " м/с.";
    }

    private static String num(double value) {
        return String.format(Locale.ROOT, "%.1f", value);
    }

    private static String describe(int code) {
        return switch (code) {
            case 0 -> "ясно";
            case 1 -> "преимущественно ясно";
            case 2 -> "переменная облачность";
            case 3 -> "пасмурно";
            case 45, 48 -> "туман";
            case 51, 53, 55 -> "морось";
            case 56, 57 -> "ледяная морось";
            case 61, 63, 65 -> "дождь";
            case 66, 67 -> "ледяной дождь";
            case 71, 73, 75 -> "снег";
            case 77 -> "снежные зёрна";
            case 80, 81, 82 -> "ливни";
            case 85, 86 -> "снегопад";
            case 95 -> "гроза";
            case 96, 99 -> "гроза с градом";
            default -> "переменная облачность";
        };
    }

    private record GeocodeResponse(List<GeocodeResult> results) {
    }

    private record GeocodeResult(
            @JsonProperty("latitude") double latitude,
            @JsonProperty("longitude") double longitude,
            String name) {
    }

    private record ForecastResponse(Current current) {
    }

    private record Current(
            @JsonProperty("temperature_2m") double temperature2m,
            @JsonProperty("relative_humidity_2m") int humidity,
            @JsonProperty("apparent_temperature") double apparent,
            @JsonProperty("weather_code") int weatherCode,
            @JsonProperty("wind_speed_10m") double windSpeed) {
    }
}
