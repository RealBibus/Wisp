package com.goping.service;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Service;

/**
 * Расшифровка голосовых сообщений.
 *
 * Основной движок — Whisper (whisper.cpp, модель base): заметно качественнее,
 * сам ставит пунктуацию и заглавные, нормально держит смесь русского и
 * английского в одном сообщении. Если Whisper недоступен — фолбэк на Vosk
 * с двумя языковыми моделями и сегментацией по паузам.
 */
@Service
public class VoiceTranscriptionService {

    private static final Logger log = LoggerFactory.getLogger(VoiceTranscriptionService.class);

    @org.springframework.beans.factory.annotation.Value("${goping.voice-model-ru:models/vosk-model-small-ru-0.22}")
    private String modelPathRu;

    @org.springframework.beans.factory.annotation.Value("${goping.voice-model-en:models/vosk-model-small-en-us-0.15}")
    private String modelPathEn;

    @org.springframework.beans.factory.annotation.Value("${goping.voice-whisper-bin:models/whisper/Release/whisper-cli.exe}")
    private String whisperBin;

    @org.springframework.beans.factory.annotation.Value("${goping.voice-whisper-model:models/whisper/ggml-base.bin}")
    private String whisperModel;

    private record LanguageModel(String language, org.vosk.Model model) {
    }

    private volatile LanguageModel[] models;

    /** true, если хотя бы одна офлайн-модель распознавания загружена. */
    public boolean isSpeechEngineAvailable() {
        return ensureModels().length > 0;
    }

    public record Recognition(String text, String language, double confidence) {
    }

    /** Расшифровка сырого PCM/WAV (16 кГц моно). */
    public synchronized Recognition recognizeSpeech(byte[] wav) {
        // 1) Whisper — основной движок (весь файл целиком).
        Recognition whisper = recognizeWithWhisper(wav);
        if (whisper != null && !whisper.text().isBlank()) return whisper;

        // 2) Фолбэк: Vosk, сегменты по паузам, каждая фраза своим языком.
        LanguageModel[] languageModels = ensureModels();
        if (languageModels.length == 0) return whisper != null ? whisper : new Recognition("", "", 0.0);
        short[] samples = extractPcm16(wav);
        int[][] segments = segments(samples);
        StringBuilder text = new StringBuilder();
        String language = "";
        double confidenceSum = 0;
        int confidenceParts = 0;
        for (int[] seg : segments) {
            byte[] pcm = toPcmBytes(samples, seg[0], seg[1]);
            Recognition best = new Recognition("", "", 0.0);
            for (LanguageModel lm : languageModels) {
                Recognition r = recognizePcm(lm, pcm);
                if (r.text().isBlank()) continue;
                if (best.text().isBlank() || r.confidence() > best.confidence()) best = r;
            }
            if (best.text().isBlank()) continue;
            if (text.length() > 0) text.append(' ');
            text.append(best.text());
            if (!best.language().isBlank()) language = best.language();
            confidenceSum += best.confidence();
            confidenceParts++;
        }
        return new Recognition(text.toString().trim(), language,
                confidenceParts > 0 ? confidenceSum / confidenceParts : 0.0);
    }

    // ---------- Whisper ----------

    /**
     * Запускает whisper-cli на WAV-файле, возвращает текст с пунктуацией.
     * null — движок недоступен; пустой текст — речь не распознана.
     */
    private Recognition recognizeWithWhisper(byte[] wav) {
        java.io.File bin = new java.io.File(whisperBin);
        java.io.File model = new java.io.File(whisperModel);
        if (!bin.isFile() || !model.isFile()) return null;
        java.io.File temp = null;
        try {
            temp = java.io.File.createTempFile("goping-voice-", ".wav");
            java.nio.file.Files.write(temp.toPath(), wav);
            ProcessBuilder pb = new ProcessBuilder(
                    bin.getAbsolutePath(),
                    "-m", model.getAbsolutePath(),
                    "-f", temp.getAbsolutePath(),
                    "-l", "auto",   // автоопределение языка
                    "-nt",          // без таймкодов
                    "-np",          // без служебного вывода
                    "-bs", "2");    // beam search — чуть точнее
            pb.directory(bin.getParentFile());
            pb.redirectErrorStream(false);
            Process process = pb.start();
            String stdout;
            try (java.io.InputStream in = process.getInputStream()) {
                stdout = new String(in.readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
            }
            if (!process.waitFor(90, java.util.concurrent.TimeUnit.SECONDS)) {
                process.destroyForcibly();
                log.warn("Whisper timed out");
                return new Recognition("", "", 0.0);
            }
            StringBuilder text = new StringBuilder();
            for (String line : stdout.split("\\R")) {
                String trimmed = line.trim();
                if (!trimmed.isEmpty()) {
                    if (text.length() > 0) text.append(' ');
                    text.append(trimmed);
                }
            }
            String value = text.toString().trim();
            // Whisper сам детектирует язык — для UI хватает пометки "engine".
            return new Recognition(value, value.isEmpty() ? "" : "auto",
                    value.isEmpty() ? 0.0 : 1.0);
        } catch (Exception e) {
            log.warn("Whisper recognition failed: {}", e.getMessage());
            return null;
        } finally {
            if (temp != null) {
                try {
                    java.nio.file.Files.deleteIfExists(temp.toPath());
                } catch (Exception ignored) {
                }
            }
        }
    }

    // ---------- сегментация по паузам ----------

    private static final int RATE = 16000;
    /** Кадр энергии: 30 мс. */
    private static final int FRAME = RATE * 30 / 1000;
    /** Пауза короче этой склейки не считается сменой фразы. */
    private static final int BRIDGE_FRAMES = 10;   // ~300 мс
    /** Минимальная длина речевого отрезка. */
    private static final int MIN_SPEECH_FRAMES = 8; // ~240 мс

    /**
     * Речевые отрезки {начало, конец} в сэмплах: кадры с энергией выше порога,
     * паузы < 300 мс склеиваются. Если тишины не найдено — весь звук одним куском.
     */
    private int[][] segments(short[] samples) {
        if (samples.length < FRAME) return new int[][]{{0, samples.length}};
        int frames = samples.length / FRAME;
        double[] energy = new double[frames];
        for (int f = 0; f < frames; f++) {
            double sum = 0;
            int off = f * FRAME;
            for (int i = 0; i < FRAME; i++) {
                double v = samples[off + i] / 32768.0;
                sum += v * v;
            }
            energy[f] = Math.sqrt(sum / FRAME);
        }
        // Порог: над уровнем фона (10-й перцентиль) — тихая запись тоже работает.
        double[] sorted = energy.clone();
        java.util.Arrays.sort(sorted);
        double noise = sorted[Math.max(0, frames / 10)];
        double threshold = Math.max(noise * 2.5, 0.005);
        if (noise <= 0) threshold = 0.01;

        java.util.List<int[]> raw = new java.util.ArrayList<>();
        int start = -1;
        for (int f = 0; f < frames; f++) {
            if (energy[f] >= threshold) {
                if (start < 0) start = f;
            } else if (start >= 0) {
                raw.add(new int[]{start, f});
                start = -1;
            }
        }
        if (start >= 0) raw.add(new int[]{start, frames});
        if (raw.isEmpty()) return new int[][]{{0, samples.length}};

        // Склейка близких отрезков и отбрасывание слишком коротких.
        java.util.List<int[]> merged = new java.util.ArrayList<>();
        int[] cur = raw.get(0);
        for (int i = 1; i < raw.size(); i++) {
            int[] next = raw.get(i);
            if (next[0] - cur[1] <= BRIDGE_FRAMES) cur[1] = next[1];
            else {
                merged.add(cur);
                cur = next;
            }
        }
        merged.add(cur);
        java.util.List<int[]> result = new java.util.ArrayList<>();
        for (int[] seg : merged) {
            if (seg[1] - seg[0] < MIN_SPEECH_FRAMES) continue;
            result.add(new int[]{seg[0] * FRAME, Math.min(samples.length, seg[1] * FRAME)});
        }
        if (result.isEmpty()) return new int[][]{{0, samples.length}};
        return result.toArray(new int[0][]);
    }

    // ---------- распознавание отрезка ----------

    private Recognition recognizePcm(LanguageModel lm, byte[] pcm) {
        try (java.io.InputStream stream = new java.io.ByteArrayInputStream(pcm);
             org.vosk.Recognizer recognizer = new org.vosk.Recognizer(lm.model(), RATE)) {
            // Слова в результате нужны для оценки уверенности (выбор языка).
            recognizer.setWords(true);
            StringBuilder text = new StringBuilder();
            double confidenceSum = 0;
            int confidenceWords = 0;
            int bytesRead;
            byte[] buffer = new byte[65536];
            while ((bytesRead = stream.read(buffer)) > 0) {
                if (recognizer.acceptWaveForm(buffer, bytesRead)) {
                    double[] c = appendResult(text, recognizer.getResult());
                    confidenceSum += c[0];
                    confidenceWords += (int) c[1];
                }
            }
            double[] c = appendResult(text, recognizer.getFinalResult());
            confidenceSum += c[0];
            confidenceWords += (int) c[1];
            double confidence = confidenceWords > 0 ? confidenceSum / confidenceWords : 0.0;
            return new Recognition(text.toString().trim(), lm.language(), confidence);
        } catch (Exception e) {
            log.warn("Vosk recognition failed ({}): {}", lm.language(), e.getMessage());
            return new Recognition("", lm.language(), 0.0);
        }
    }

    /** Добавляет текст результата; возвращает {сумма уверенностей, число слов}. */
    private double[] appendResult(StringBuilder text, String json) {
        double sum = 0;
        int words = 0;
        try {
            com.fasterxml.jackson.databind.JsonNode node =
                    new com.fasterxml.jackson.databind.ObjectMapper().readTree(json);
            String value = node.path("text").asText("");
            if (!value.isBlank()) {
                if (text.length() > 0) text.append(' ');
                text.append(value);
            }
            if (node.has("result") && node.get("result").isArray()) {
                for (com.fasterxml.jackson.databind.JsonNode w : node.get("result")) {
                    // Vosk отдаёт уверенность слова в поле "conf".
                    sum += w.path("conf").asDouble(0.5);
                    words++;
                }
            }
        } catch (Exception ignored) {
        }
        return new double[]{sum, words};
    }

    // ---------- разбор WAV ----------

    /** Достаёт PCM16-сэмплы из WAV (ищет chunk "data"); при неудаче — срез после 44-байтного заголовка. */
    private static short[] extractPcm16(byte[] wav) {
        int dataOffset = -1;
        int dataLength = wav.length - 44;
        for (int i = 12; i + 8 <= wav.length; ) {
            String id = new String(wav, i, 4, java.nio.charset.StandardCharsets.US_ASCII);
            int size = (wav[i + 4] & 0xFF) | (wav[i + 5] & 0xFF) << 8
                    | (wav[i + 6] & 0xFF) << 16 | (wav[i + 7] & 0xFF) << 24;
            if ("data".equals(id)) {
                dataOffset = i + 8;
                dataLength = Math.min(size, wav.length - dataOffset);
                break;
            }
            i += 8 + size + (size % 2);
        }
        if (dataOffset < 0 || dataLength <= 0) return new short[0];
        short[] samples = new short[dataLength / 2];
        for (int i = 0; i < samples.length; i++) {
            samples[i] = (short) ((wav[dataOffset + 2 * i] & 0xFF) | (wav[dataOffset + 2 * i + 1]) << 8);
        }
        return samples;
    }

    private static byte[] toPcmBytes(short[] samples, int from, int to) {
        int n = to - from;
        byte[] out = new byte[n * 2];
        for (int i = 0; i < n; i++) {
            out[2 * i] = (byte) (samples[from + i] & 0xFF);
            out[2 * i + 1] = (byte) ((samples[from + i] >> 8) & 0xFF);
        }
        return out;
    }

    private LanguageModel[] ensureModels() {
        LanguageModel[] loaded = models;
        if (loaded != null) return loaded;
        synchronized (this) {
            if (models != null) return models;
            java.util.List<LanguageModel> list = new java.util.ArrayList<>();
            for (String[] spec : new String[][]{{"ru", modelPathRu}, {"en", modelPathEn}}) {
                java.io.File dir = new java.io.File(spec[1]);
                if (!dir.isDirectory()) {
                    log.warn("Vosk model '{}' not found at {}", spec[0], spec[1]);
                    continue;
                }
                try {
                    list.add(new LanguageModel(spec[0], new org.vosk.Model(dir.getAbsolutePath())));
                    log.info("Vosk speech model '{}' loaded from {}", spec[0], spec[1]);
                } catch (Exception e) {
                    log.warn("Vosk model '{}' load failed: {}", spec[0], e.getMessage());
                }
            }
            models = list.toArray(new LanguageModel[0]);
            return models;
        }
    }
}
