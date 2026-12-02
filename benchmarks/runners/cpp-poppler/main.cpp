#include <algorithm>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <memory>
#include <sstream>
#include <stdexcept>
#include <string>
#include <sys/resource.h>
#include <vector>

#include "poppler-document.h"
#include "poppler-page.h"
#include "poppler-version.h"

namespace fs = std::filesystem;

namespace {

struct SuiteFile {
    std::string rel_path;
    int pages = 0;
};

struct CorpusItem {
    std::string full_path;
    long long file_size = 0;
    std::vector<char> bytes;
    int manifest_pages = 0;
};

// Minimal recursive JSON string/object extractor for corpus.json
class JsonScanner {
public:
    explicit JsonScanner(const std::string& s) : s_(s) {}

    void skip_ws() {
        while (pos_ < s_.size() && std::isspace(static_cast<unsigned char>(s_[pos_]))) {
            ++pos_;
        }
    }

    char peek() {
        skip_ws();
        return pos_ < s_.size() ? s_[pos_] : '\0';
    }

    void expect(char c) {
        skip_ws();
        if (pos_ >= s_.size() || s_[pos_] != c) {
            throw std::runtime_error(std::string("Expected '") + c + "' in JSON");
        }
        ++pos_;
    }

    std::string read_string() {
        expect('"');
        std::string out;
        while (pos_ < s_.size()) {
            char c = s_[pos_++];
            if (c == '"') return out;
            if (c == '\\' && pos_ < s_.size()) {
                char esc = s_[pos_++];
                out.push_back(esc);
            } else {
                out.push_back(c);
            }
        }
        throw std::runtime_error("Unterminated JSON string");
    }

    long long read_int() {
        skip_ws();
        size_t start = pos_;
        if (pos_ < s_.size() && s_[pos_] == '-') ++pos_;
        while (pos_ < s_.size() && (std::isdigit(static_cast<unsigned char>(s_[pos_])) || s_[pos_] == '.')) {
            ++pos_;
        }
        return std::stoll(s_.substr(start, pos_ - start));
    }

    void skip_value() {
        char c = peek();
        if (c == '"') {
            (void)read_string();
        } else if (c == '{') {
            expect('{');
            if (peek() != '}') {
                while (true) {
                    (void)read_string();
                    expect(':');
                    skip_value();
                    if (peek() == ',') { expect(','); continue; }
                    break;
                }
            }
            expect('}');
        } else if (c == '[') {
            expect('[');
            if (peek() != ']') {
                while (true) {
                    skip_value();
                    if (peek() == ',') { expect(','); continue; }
                    break;
                }
            }
            expect(']');
        } else {
            while (pos_ < s_.size() && s_[pos_] != ',' && s_[pos_] != '}' && s_[pos_] != ']' &&
                   !std::isspace(static_cast<unsigned char>(s_[pos_]))) {
                ++pos_;
            }
        }
    }

    std::vector<SuiteFile> parse_corpus(const std::string& target_suite, std::string& default_root) {
        std::vector<SuiteFile> files;
        expect('{');
        while (peek() != '}') {
            std::string k = read_string();
            expect(':');
            if (k == "default_root") {
                default_root = read_string();
            } else if (k == "suites") {
                expect('{');
                while (peek() != '}') {
                    std::string sname = read_string();
                    expect(':');
                    if (sname == target_suite) {
                        expect('{');
                        while (peek() != '}') {
                            std::string sk = read_string();
                            expect(':');
                            if (sk == "files") {
                                expect('[');
                                while (peek() != ']') {
                                    SuiteFile sf;
                                    expect('{');
                                    while (peek() != '}') {
                                        std::string fk = read_string();
                                        expect(':');
                                        if (fk == "path") sf.rel_path = read_string();
                                        else if (fk == "pages") sf.pages = static_cast<int>(read_int());
                                        else skip_value();
                                        if (peek() == ',') expect(',');
                                    }
                                    expect('}');
                                    files.push_back(sf);
                                    if (peek() == ',') expect(',');
                                }
                                expect(']');
                            } else {
                                skip_value();
                            }
                            if (peek() == ',') expect(',');
                        }
                        expect('}');
                    } else {
                        skip_value();
                    }
                    if (peek() == ',') expect(',');
                }
                expect('}');
            } else {
                skip_value();
            }
            if (peek() == ',') expect(',');
        }
        expect('}');
        return files;
    }

private:
    const std::string& s_;
    size_t pos_ = 0;
};

std::string read_text_file(const std::string& p) {
    std::ifstream ifs(p, std::ios::binary);
    if (!ifs) throw std::runtime_error("Failed to open: " + p);
    std::ostringstream oss;
    oss << ifs.rdbuf();
    return oss.str();
}

std::vector<char> read_binary_file(const std::string& p) {
    std::ifstream ifs(p, std::ios::binary | std::ios::ate);
    if (!ifs) throw std::runtime_error("Failed to open: " + p);
    auto sz = ifs.tellg();
    ifs.seekg(0, std::ios::beg);
    std::vector<char> buf(static_cast<size_t>(sz));
    if (sz > 0 && !ifs.read(buf.data(), sz)) {
        throw std::runtime_error("Failed to read: " + p);
    }
    return buf;
}

uint64_t fnv1a_64_update(uint64_t h, const std::string& s) {
    for (unsigned char c : s) {
        h ^= c;
        h *= 1099511628211ULL;
    }
    return h;
}

struct Metrics {
    int pages = 0;
    long long chars = 0;
    long long words = 0;
    std::string checksum;
};

Metrics run_once(const std::string& task, const std::string& mode, const std::vector<CorpusItem>& items, bool compute_checksum) {
    Metrics m;
    uint64_t h = 14695981039346656037ULL;
    const bool is_mem = (mode == "mem");
    const bool is_words = (task == "words");
    double bbox_accum = 0.0;

    for (const auto& item : items) {
        std::unique_ptr<poppler::document> doc(
            is_mem
                ? poppler::document::load_from_raw_data(item.bytes.data(), static_cast<int>(item.bytes.size()))
                : poppler::document::load_from_file(item.full_path));
        if (!doc) {
            throw std::runtime_error("Poppler failed to load " + item.full_path);
        }
        int n = doc->pages();
        m.pages += n;
        for (int i = 0; i < n; ++i) {
            std::unique_ptr<poppler::page> pg(doc->create_page(i));
            if (!pg) continue;
            if (is_words) {
                std::vector<poppler::text_box> boxes = pg->text_list();
                for (const auto& box : boxes) {
                    poppler::rectf bbox = box.bbox();
                    bbox_accum += bbox.left() + bbox.top() + bbox.width() + bbox.height();
                    poppler::byte_array utf8 = box.text().to_utf8();
                    bool in_word = false;
                    std::string word;
                    for (char ch : utf8) {
                        if (std::isspace(static_cast<unsigned char>(ch))) {
                            if (in_word) {
                                ++m.words;
                                if (compute_checksum) h = fnv1a_64_update(h, word);
                                word.clear();
                                in_word = false;
                            }
                        } else {
                            ++m.chars;
                            in_word = true;
                            if (compute_checksum) word.push_back(ch);
                        }
                    }
                    if (in_word) {
                        ++m.words;
                        if (compute_checksum) h = fnv1a_64_update(h, word);
                    }
                }
            } else {
                poppler::byte_array utf8 = pg->text().to_utf8();
                bool in_word = false;
                std::string word;
                for (char ch : utf8) {
                    if (std::isspace(static_cast<unsigned char>(ch))) {
                        if (in_word) {
                            ++m.words;
                            if (compute_checksum) h = fnv1a_64_update(h, word);
                            word.clear();
                            in_word = false;
                        }
                    } else {
                        ++m.chars;
                        in_word = true;
                        if (compute_checksum) word.push_back(ch);
                    }
                }
                if (in_word) {
                    ++m.words;
                    if (compute_checksum) h = fnv1a_64_update(h, word);
                }
            }
        }
    }

    if (std::isnan(bbox_accum)) --m.words;
    if (compute_checksum) {
        std::ostringstream oss;
        oss << "fnv64:" << std::hex << h;
        m.checksum = oss.str();
    }
    return m;
}

long long get_peak_rss_bytes() {
    struct rusage ru{};
    if (getrusage(RUSAGE_SELF, &ru) == 0) {
        return static_cast<long long>(ru.ru_maxrss) * 1024LL;
    }
    return 0;
}

}  // namespace

int main(int argc, char** argv) {
    bool list_libs = false;
    std::string task = "text";
    std::string manifest;
    std::string suite;
    std::string mode = "mem";
    std::string corpus_dir;
    int warmup = 1;
    int iters = 5;

    for (int i = 1; i < argc; ++i) {
        std::string a = argv[i];
        if (a == "--list-libraries") list_libs = true;
        else if (a == "--task" && i + 1 < argc) task = argv[++i];
        else if (a == "--manifest" && i + 1 < argc) manifest = argv[++i];
        else if (a == "--suite" && i + 1 < argc) suite = argv[++i];
        else if (a == "--mode" && i + 1 < argc) mode = argv[++i];
        else if (a == "--warmup" && i + 1 < argc) warmup = std::stoi(argv[++i]);
        else if (a == "--iters" && i + 1 < argc) iters = std::stoi(argv[++i]);
        else if (a == "--corpus-dir" && i + 1 < argc) corpus_dir = argv[++i];
        else if (a == "--library" && i + 1 < argc) ++i;
    }

    std::string ver = poppler::version_string();
    if (list_libs) {
        std::cout << "{\n"
                  << "  \"ecosystem\": \"cpp\",\n"
                  << "  \"runtime\": \"C++17 (libpoppler-cpp)\",\n"
                  << "  \"libraries\": [\n"
                  << "    {\n"
                  << "      \"library\": \"poppler-cpp\",\n"
                  << "      \"version\": \"" << ver << "\",\n"
                  << "      \"available\": true,\n"
                  << "      \"tasks\": [\"text\", \"words\"],\n"
                  << "      \"modes\": [\"mem\", \"disk\"]\n"
                  << "    }\n"
                  << "  ]\n"
                  << "}\n";
        return 0;
    }

    if (task != "text" && task != "words") {
        std::cerr << "Unsupported task for cpp-poppler: " << task << "\n";
        return 2;
    }

    fs::path manifest_path = fs::absolute(manifest);
    fs::path repo_root = manifest_path.parent_path().parent_path();
    std::string json_txt = read_text_file(manifest_path.string());
    std::string default_root = "test/pdfs/pdfjs";
    JsonScanner scanner(json_txt);
    auto files = scanner.parse_corpus(suite, default_root);
    if (files.empty()) {
        std::cerr << "Suite not found or empty: " << suite << "\n";
        return 1;
    }

    fs::path base_dir = corpus_dir.empty() ? (repo_root / default_root) : fs::absolute(corpus_dir);
    std::vector<CorpusItem> items;
    long long input_bytes = 0;
    const bool preload = (mode == "mem");
    for (const auto& f : files) {
        fs::path fp = base_dir / f.rel_path;
        if (!fs::exists(fp)) fp = repo_root / default_root / f.rel_path;
        CorpusItem ci;
        ci.full_path = fp.string();
        if (preload) {
            ci.bytes = read_binary_file(ci.full_path);
            ci.file_size = static_cast<long long>(ci.bytes.size());
        } else {
            ci.file_size = static_cast<long long>(fs::file_size(fp));
        }
        ci.manifest_pages = f.pages;
        input_bytes += ci.file_size;
        items.push_back(std::move(ci));
    }

    for (int w = 0; w < warmup; ++w) {
        (void)run_once(task, mode, items, false);
    }

    std::vector<double> timings_us;
    timings_us.reserve(iters);
    for (int it = 0; it < iters; ++it) {
        auto t0 = std::chrono::steady_clock::now();
        (void)run_once(task, mode, items, false);
        auto t1 = std::chrono::steady_clock::now();
        double us = std::chrono::duration<double, std::micro>(t1 - t0).count();
        timings_us.push_back(us);
    }

    long long peak_rss = get_peak_rss_bytes();
    Metrics final_metrics = run_once(task, mode, items, true);

    std::vector<double> sorted = timings_us;
    std::sort(sorted.begin(), sorted.end());
    size_t n = sorted.size();
    double sum = 0.0;
    for (double v : sorted) sum += v;
    double mean_us = sum / n;
    double median_us = (n % 2 == 1) ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
    size_t p95_idx = std::min(n - 1, static_cast<size_t>(std::ceil(0.95 * n)) - 1);
    double var = 0.0;
    if (n > 1) {
        for (double v : sorted) var += (v - mean_us) * (v - mean_us);
        var /= (n - 1);
    }
    double sec = median_us / 1e6;
    double mbps = sec > 0 ? (input_bytes / (1024.0 * 1024.0)) / sec : 0.0;
    double pps = sec > 0 ? final_metrics.pages / sec : 0.0;

    std::cout << "{\"schema_version\":1"
              << ",\"library\":\"poppler-cpp\""
              << ",\"version\":\"" << ver << "\""
              << ",\"runtime\":\"C++17 (libpoppler-cpp)\""
              << ",\"ecosystem\":\"cpp\""
              << ",\"task\":\"" << task << "\""
              << ",\"suite\":\"" << suite << "\""
              << ",\"mode\":\"" << mode << "\""
              << ",\"input_bytes\":" << input_bytes
              << ",\"input_files\":" << items.size()
              << ",\"iterations_us\":[";
    for (size_t i = 0; i < timings_us.size(); ++i) {
        if (i > 0) std::cout << ",";
        std::cout << timings_us[i];
    }
    std::cout << "],\"summary\":{\"median_us\":" << median_us
              << ",\"mean_us\":" << mean_us
              << ",\"p95_us\":" << sorted[p95_idx]
              << ",\"stddev_us\":" << std::sqrt(var)
              << ",\"min_us\":" << sorted.front()
              << ",\"max_us\":" << sorted.back()
              << ",\"mb_per_sec\":" << mbps
              << ",\"pages_per_sec\":" << pps
              << "},\"peak_rss_bytes\":" << peak_rss
              << ",\"verification\":{\"pages\":" << final_metrics.pages
              << ",\"chars\":" << final_metrics.chars
              << ",\"words\":" << final_metrics.words
              << ",\"output_bytes\":0"
              << ",\"checksum\":\"" << final_metrics.checksum << "\"}"
              << "}\n";
    return 0;
}
