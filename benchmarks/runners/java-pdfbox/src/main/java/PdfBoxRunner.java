import com.google.gson.Gson;
import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import org.apache.pdfbox.Loader;
import org.apache.pdfbox.io.IOUtils;
import org.apache.pdfbox.io.RandomAccessReadBuffer;
import org.apache.pdfbox.multipdf.PDFMergerUtility;
import org.apache.pdfbox.multipdf.Splitter;
import org.apache.pdfbox.pdmodel.PDDocument;
import org.apache.pdfbox.text.PDFTextStripper;
import org.apache.pdfbox.text.TextPosition;
import org.apache.pdfbox.util.Version;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HexFormat;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

public final class PdfBoxRunner {
    private static final class CorpusItem {
        final Path path;
        final long size;
        final byte[] bytes;
        final int manifestPages;

        CorpusItem(Path path, long size, byte[] bytes, int manifestPages) {
            this.path = path;
            this.size = size;
            this.bytes = bytes;
            this.manifestPages = manifestPages;
        }
    }

    private static final class Metrics {
        int pages;
        long chars;
        long words;
        long images;
        long outputBytes;
        String checksum = "";
    }

    private static final class WordSpatialStripper extends PDFTextStripper {
        final Metrics metrics;
        final MessageDigest sha;
        double bboxAccum;

        WordSpatialStripper(Metrics metrics, MessageDigest sha) throws IOException {
            super();
            this.metrics = metrics;
            this.sha = sha;
        }

        @Override
        protected void writeString(String text, List<TextPosition> textPositions) throws IOException {
            if (text == null || text.isEmpty()) {
                return;
            }
            int len = text.length();
            int posCount = textPositions.size();
            int i = 0;
            while (i < len) {
                while (i < len && Character.isWhitespace(text.charAt(i))) {
                    i++;
                }
                int start = i;
                while (i < len && !Character.isWhitespace(text.charAt(i))) {
                    i++;
                }
                if (i > start) {
                    metrics.words++;
                    metrics.chars += (i - start);
                    if (start < posCount) {
                        TextPosition first = textPositions.get(start);
                        TextPosition last = textPositions.get(Math.min(i - 1, posCount - 1));
                        bboxAccum += (last.getXDirAdj() + last.getWidthDirAdj() - first.getXDirAdj())
                                + Math.max(first.getHeight(), last.getHeight());
                    }
                    if (sha != null) {
                        sha.update(text.substring(start, i).getBytes(StandardCharsets.UTF_8));
                    }
                }
            }
        }
    }

    public static void main(String[] args) throws Exception {
        boolean listLibraries = false;
        String task = null;
        String manifest = null;
        String suite = null;
        String mode = "mem";
        String corpusDir = null;
        int warmup = 1;
        int iters = 5;

        for (int i = 0; i < args.length; i++) {
            switch (args[i]) {
                case "--list-libraries" -> listLibraries = true;
                case "--task" -> task = args[++i].toLowerCase(Locale.ROOT);
                case "--manifest" -> manifest = args[++i];
                case "--suite" -> suite = args[++i];
                case "--mode" -> mode = args[++i].toLowerCase(Locale.ROOT);
                case "--warmup" -> warmup = Integer.parseInt(args[++i]);
                case "--iters" -> iters = Integer.parseInt(args[++i]);
                case "--corpus-dir" -> corpusDir = args[++i];
                case "--library" -> i++;
                default -> { }
            }
        }

        String pdfboxVer = Version.getVersion();
        if (pdfboxVer == null || pdfboxVer.isBlank()) {
            pdfboxVer = "3.0.8";
        }
        String runtime = "Java " + System.getProperty("java.version");

        if (listLibraries) {
            Map<String, Object> lib = new LinkedHashMap<>();
            lib.put("library", "pdfbox");
            lib.put("version", pdfboxVer);
            lib.put("available", true);
            lib.put("tasks", List.of("text", "words", "merge", "split", "rewrite"));
            lib.put("modes", List.of("mem", "disk"));

            Map<String, Object> catalog = new LinkedHashMap<>();
            catalog.put("ecosystem", "java");
            catalog.put("runtime", runtime);
            catalog.put("libraries", List.of(lib));

            System.out.println(new GsonBuilder().setPrettyPrinting().create().toJson(catalog));
            return;
        }

        if (task == null || manifest == null || suite == null) {
            System.err.println("Usage: --task <text|words|merge|split|rewrite> --manifest <path> --suite <name> [--warmup N] [--iters N] [--mode mem|disk]");
            System.exit(2);
        }

        List<CorpusItem> items = loadCorpus(manifest, suite, corpusDir, mode);
        long inputBytes = 0;
        int manifestPages = 0;
        for (CorpusItem item : items) {
            inputBytes += item.size;
            manifestPages += item.manifestPages;
        }

        for (int w = 0; w < warmup; w++) {
            executeOnce(task, mode, items, false);
        }

        double[] timingsUs = new double[iters];
        for (int it = 0; it < iters; it++) {
            long t0 = System.nanoTime();
            executeOnce(task, mode, items, false);
            long t1 = System.nanoTime();
            timingsUs[it] = (t1 - t0) / 1_000.0;
        }

        long peakRss = getPeakRssBytes();
        Metrics finalMetrics = executeOnce(task, mode, items, true);

        double[] sorted = Arrays.copyOf(timingsUs, timingsUs.length);
        Arrays.sort(sorted);
        int n = sorted.length;
        double sum = 0.0;
        for (double v : timingsUs) sum += v;
        double meanUs = sum / n;
        double medianUs = (n % 2 == 1) ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
        int p95Idx = Math.min(n - 1, Math.max(0, (int) Math.ceil(0.95 * n) - 1));
        double p95Us = sorted[p95Idx];
        double variance = 0.0;
        if (n > 1) {
            for (double v : timingsUs) variance += (v - meanUs) * (v - meanUs);
            variance /= (n - 1);
        }
        double stddevUs = Math.sqrt(variance);
        double sec = medianUs / 1_000_000.0;
        int pages = finalMetrics.pages > 0 ? finalMetrics.pages : manifestPages;
        double mbPerSec = sec > 0 ? (inputBytes / (1024.0 * 1024.0)) / sec : 0.0;
        double pagesPerSec = sec > 0 ? pages / sec : 0.0;

        List<Double> itersList = new ArrayList<>(n);
        for (double v : timingsUs) itersList.add(round3(v));

        Map<String, Object> summary = new LinkedHashMap<>();
        summary.put("median_us", round3(medianUs));
        summary.put("mean_us", round3(meanUs));
        summary.put("p95_us", round3(p95Us));
        summary.put("stddev_us", round3(stddevUs));
        summary.put("min_us", round3(sorted[0]));
        summary.put("max_us", round3(sorted[n - 1]));
        summary.put("mb_per_sec", round3(mbPerSec));
        summary.put("pages_per_sec", round3(pagesPerSec));

        Map<String, Object> verification = new LinkedHashMap<>();
        verification.put("pages", pages);
        verification.put("chars", finalMetrics.chars);
        verification.put("words", finalMetrics.words);
        verification.put("images", finalMetrics.images);
        verification.put("output_bytes", finalMetrics.outputBytes);
        verification.put("checksum", finalMetrics.checksum);

        Map<String, Object> root = new LinkedHashMap<>();
        root.put("schema_version", 1);
        root.put("library", "pdfbox");
        root.put("version", pdfboxVer);
        root.put("runtime", runtime);
        root.put("ecosystem", "java");
        root.put("task", task);
        root.put("suite", suite);
        root.put("mode", mode);
        root.put("input_bytes", inputBytes);
        root.put("input_files", items.size());
        root.put("iterations_us", itersList);
        root.put("summary", summary);
        root.put("peak_rss_bytes", peakRss);
        root.put("verification", verification);

        System.out.println(new Gson().toJson(root));
    }

    private static List<CorpusItem> loadCorpus(String manifestPath, String suiteName, String corpusDir, String mode) throws IOException {
        Path fullManifest = Path.of(manifestPath).toAbsolutePath().normalize();
        Path repoRoot = fullManifest.getParent().getParent();
        JsonObject root = JsonParser.parseString(Files.readString(fullManifest, StandardCharsets.UTF_8)).getAsJsonObject();
        String defaultRel = root.has("default_root") ? root.get("default_root").getAsString() : "test/pdfs/pdfjs";
        Path baseDir = (corpusDir != null && !corpusDir.isBlank())
                ? Path.of(corpusDir).toAbsolutePath().normalize()
                : repoRoot.resolve(defaultRel).normalize();

        JsonObject suiteObj = root.getAsJsonObject("suites").getAsJsonObject(suiteName);
        if (suiteObj == null) {
            throw new IllegalArgumentException("Suite not found: " + suiteName);
        }
        boolean preload = "mem".equals(mode);
        JsonArray filesArr = suiteObj.getAsJsonArray("files");
        List<CorpusItem> out = new ArrayList<>(filesArr.size());
        for (JsonElement el : filesArr) {
            JsonObject f = el.getAsJsonObject();
            String rel = f.get("path").getAsString();
            Path fp = baseDir.resolve(rel).normalize();
            if (!Files.exists(fp)) {
                fp = repoRoot.resolve(defaultRel).resolve(rel).normalize();
            }
            int pages = f.has("pages") ? f.get("pages").getAsInt() : 0;
            byte[] bytes = preload ? Files.readAllBytes(fp) : null;
            long size = preload ? bytes.length : Files.size(fp);
            out.add(new CorpusItem(fp, size, bytes, pages));
        }
        return out;
    }

    private static PDDocument openDocument(CorpusItem item, String mode) throws IOException {
        return "mem".equals(mode) ? Loader.loadPDF(item.bytes) : Loader.loadPDF(item.path.toFile());
    }

    private static Metrics executeOnce(String task, String mode, List<CorpusItem> items, boolean computeChecksum) throws Exception {
        Metrics m = new Metrics();
        MessageDigest sha = computeChecksum ? MessageDigest.getInstance("SHA-256") : null;

        switch (task) {
            case "text" -> {
                PDFTextStripper stripper = new PDFTextStripper();
                for (CorpusItem it : items) {
                    try (PDDocument doc = openDocument(it, mode)) {
                        m.pages += doc.getNumberOfPages();
                        String txt = stripper.getText(doc);
                        countWords(txt, m, sha);
                    }
                }
            }
            case "words" -> {
                WordSpatialStripper stripper = new WordSpatialStripper(m, sha);
                for (CorpusItem it : items) {
                    try (PDDocument doc = openDocument(it, mode)) {
                        m.pages += doc.getNumberOfPages();
                        stripper.getText(doc);
                    }
                }
                if (Double.isNaN(stripper.bboxAccum)) {
                    m.words--;
                }
            }
            case "merge" -> {
                PDFMergerUtility merger = new PDFMergerUtility();
                for (CorpusItem it : items) {
                    if ("mem".equals(mode)) {
                        merger.addSource(new RandomAccessReadBuffer(it.bytes));
                    } else {
                        File f = it.path.toFile();
                        merger.addSource(f);
                    }
                }
                ByteArrayOutputStream baos = new ByteArrayOutputStream();
                merger.setDestinationStream(baos);
                merger.mergeDocuments(IOUtils.createMemoryOnlyStreamCache());
                byte[] outBytes = baos.toByteArray();
                m.outputBytes = outBytes.length;
                if (computeChecksum) {
                    try (PDDocument merged = Loader.loadPDF(outBytes)) {
                        m.pages = merged.getNumberOfPages();
                    }
                    sha.update(outBytes);
                } else {
                    for (CorpusItem it : items) m.pages += it.manifestPages;
                }
            }
            case "split" -> {
                Splitter splitter = new Splitter();
                for (CorpusItem it : items) {
                    try (PDDocument src = openDocument(it, mode)) {
                        List<PDDocument> parts = splitter.split(src);
                        m.pages += parts.size();
                        for (PDDocument part : parts) {
                            try (part) {
                                ByteArrayOutputStream baos = new ByteArrayOutputStream();
                                part.save(baos);
                                byte[] raw = baos.toByteArray();
                                m.outputBytes += raw.length;
                                if (sha != null) sha.update(raw);
                            }
                        }
                    }
                }
            }
            case "rewrite" -> {
                for (CorpusItem it : items) {
                    try (PDDocument doc = openDocument(it, mode)) {
                        m.pages += doc.getNumberOfPages();
                        ByteArrayOutputStream baos = new ByteArrayOutputStream();
                        doc.save(baos);
                        byte[] raw = baos.toByteArray();
                        m.outputBytes += raw.length;
                        if (sha != null) sha.update(raw);
                    }
                }
            }
            default -> throw new IllegalArgumentException("Unsupported task: " + task);
        }

        if (sha != null) {
            m.checksum = HexFormat.of().formatHex(sha.digest());
        }
        return m;
    }

    private static void countWords(String txt, Metrics m, MessageDigest sha) {
        if (txt == null || txt.isEmpty()) return;
        int i = 0;
        int n = txt.length();
        while (i < n) {
            while (i < n && Character.isWhitespace(txt.charAt(i))) i++;
            int start = i;
            while (i < n && !Character.isWhitespace(txt.charAt(i))) i++;
            if (i > start) {
                m.words++;
                m.chars += (i - start);
                if (sha != null) {
                    sha.update(txt.substring(start, i).getBytes(StandardCharsets.UTF_8));
                }
            }
        }
    }

    private static long getPeakRssBytes() {
        try {
            Path status = Path.of("/proc/self/status");
            if (Files.exists(status)) {
                for (String line : Files.readAllLines(status)) {
                    if (line.startsWith("VmHWM:")) {
                        String[] parts = line.trim().split("\\s+");
                        if (parts.length >= 2) {
                            return Long.parseLong(parts[1]) * 1024L;
                        }
                    }
                }
            }
        } catch (Exception ignored) { }
        return Runtime.getRuntime().totalMemory();
    }

    private static double round3(double v) {
        return Math.round(v * 1000.0) / 1000.0;
    }
}
