package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"math"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"sort"
	"strings"
	"time"

	"github.com/pdfcpu/pdfcpu/pkg/api"
	"github.com/pdfcpu/pdfcpu/pkg/pdfcpu/model"
)

func getPdfcpuVersion() string {
	if bi, ok := debug.ReadBuildInfo(); ok {
		for _, dep := range bi.Deps {
			if dep.Path == "github.com/pdfcpu/pdfcpu" && dep.Version != "" {
				return strings.TrimPrefix(dep.Version, "v")
			}
		}
	}
	return "unknown"
}

type manifestDoc struct {
	DefaultRoot string                 `json:"default_root"`
	Suites      map[string]suiteConfig `json:"suites"`
}

type suiteConfig struct {
	Files []suiteFile `json:"files"`
}

type suiteFile struct {
	Path  string `json:"path"`
	Bytes int64  `json:"bytes"`
	Pages int    `json:"pages"`
}

type corpusItem struct {
	Path          string
	Size          int64
	Bytes         []byte
	ManifestPages int
}

type summaryStats struct {
	MedianUs    float64 `json:"median_us"`
	MeanUs      float64 `json:"mean_us"`
	P95Us       float64 `json:"p95_us"`
	StddevUs    float64 `json:"stddev_us"`
	MinUs       float64 `json:"min_us"`
	MaxUs       float64 `json:"max_us"`
	MbPerSec    float64 `json:"mb_per_sec"`
	PagesPerSec float64 `json:"pages_per_sec"`
}

type verificationInfo struct {
	Pages       int    `json:"pages"`
	Chars       int64  `json:"chars"`
	Words       int64  `json:"words"`
	Images      int64  `json:"images"`
	OutputBytes int64  `json:"output_bytes"`
	Checksum    string `json:"checksum"`
}

type benchOutput struct {
	SchemaVersion int              `json:"schema_version"`
	Library       string           `json:"library"`
	Version       string           `json:"version"`
	Runtime       string           `json:"runtime"`
	Ecosystem     string           `json:"ecosystem"`
	Task          string           `json:"task"`
	Suite         string           `json:"suite"`
	Mode          string           `json:"mode"`
	InputBytes    int64            `json:"input_bytes"`
	InputFiles    int              `json:"input_files"`
	IterationsUs  []float64        `json:"iterations_us"`
	Summary       summaryStats     `json:"summary"`
	PeakRssBytes  int64            `json:"peak_rss_bytes"`
	Verification  verificationInfo `json:"verification"`
}

func loadCorpus(manifestPath, suiteName, corpusDir, mode string) ([]corpusItem, error) {
	fullManifest, err := filepath.Abs(manifestPath)
	if err != nil {
		return nil, err
	}
	repoRoot := filepath.Dir(filepath.Dir(fullManifest))
	raw, err := os.ReadFile(fullManifest)
	if err != nil {
		return nil, err
	}
	var doc manifestDoc
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, err
	}
	defaultRel := doc.DefaultRoot
	if defaultRel == "" {
		defaultRel = filepath.Join("test", "pdfs", "pdfjs")
	}
	baseDir := filepath.Join(repoRoot, defaultRel)
	if corpusDir != "" {
		baseDir, _ = filepath.Abs(corpusDir)
	}
	suite, ok := doc.Suites[suiteName]
	if !ok {
		return nil, fmt.Errorf("suite %q not found in %s", suiteName, fullManifest)
	}

	preload := mode == "mem"
	out := make([]corpusItem, 0, len(suite.Files))
	for _, f := range suite.Files {
		fp := filepath.Join(baseDir, f.Path)
		if _, err := os.Stat(fp); err != nil {
			fp = filepath.Join(repoRoot, defaultRel, f.Path)
		}
		var b []byte
		var sz int64
		if preload {
			b, err = os.ReadFile(fp)
			if err != nil {
				return nil, err
			}
			sz = int64(len(b))
		} else {
			st, err := os.Stat(fp)
			if err != nil {
				return nil, err
			}
			sz = st.Size()
		}
		out = append(out, corpusItem{Path: fp, Size: sz, Bytes: b, ManifestPages: f.Pages})
	}
	return out, nil
}

func runOnce(task, mode string, items []corpusItem, conf *model.Configuration, computeChecksum bool) (int, int64, string, error) {
	ctx := context.Background()
	if task == "merge" {
		readers := make([]io.ReadSeeker, len(items))
		var openedFiles []*os.File
		defer func() {
			for _, f := range openedFiles {
				_ = f.Close()
			}
		}()

		if mode == "mem" {
			for i, it := range items {
				readers[i] = bytes.NewReader(it.Bytes)
			}
		} else {
			openedFiles = make([]*os.File, 0, len(items))
			for i, it := range items {
				f, err := os.Open(it.Path)
				if err != nil {
					return 0, 0, "", err
				}
				openedFiles = append(openedFiles, f)
				readers[i] = f
			}
		}

		var outBuf bytes.Buffer
		if err := api.MergeRaw(ctx, readers, &outBuf, false, conf); err != nil {
			return 0, 0, "", err
		}
		outBytes := outBuf.Bytes()
		pages := 0
		ck := ""
		if computeChecksum {
			cnt, err := api.PageCount(ctx, bytes.NewReader(outBytes), conf)
			if err != nil {
				return 0, 0, "", err
			}
			pages = cnt
			sum := sha256.Sum256(outBytes)
			ck = hex.EncodeToString(sum[:])
		}
		return pages, int64(len(outBytes)), ck, nil
	}

	if task == "split" {
		var totalBytes int64
		pages := 0
		h := sha256.New()
		for _, it := range items {
			var spans []*api.PageSpan
			var err error
			if mode == "mem" {
				spans, err = api.SplitRaw(ctx, bytes.NewReader(it.Bytes), 1, conf)
			} else {
				var f *os.File
				f, err = os.Open(it.Path)
				if err != nil {
					return 0, 0, "", err
				}
				spans, err = api.SplitRaw(ctx, f, 1, conf)
				_ = f.Close()
			}
			if err != nil {
				return 0, 0, "", err
			}
			for _, sp := range spans {
				b, err := io.ReadAll(sp.Reader)
				if err != nil {
					return 0, 0, "", err
				}
				totalBytes += int64(len(b))
				if computeChecksum {
					cnt, err := api.PageCount(ctx, bytes.NewReader(b), conf)
					if err != nil {
						return 0, 0, "", err
					}
					pages += cnt
					h.Write(b)
				} else {
					pages++
				}
			}
		}
		ck := ""
		if computeChecksum {
			ck = hex.EncodeToString(h.Sum(nil))
		}
		return pages, totalBytes, ck, nil
	}

	if task == "rewrite" {
		var totalBytes int64
		pages := 0
		h := sha256.New()
		for _, it := range items {
			var outBuf bytes.Buffer
			var err error
			if mode == "mem" {
				err = api.Optimize(ctx, bytes.NewReader(it.Bytes), &outBuf, conf, nil)
			} else {
				var f *os.File
				f, err = os.Open(it.Path)
				if err != nil {
					return 0, 0, "", err
				}
				err = api.Optimize(ctx, f, &outBuf, conf, nil)
				_ = f.Close()
			}
			if err != nil {
				return 0, 0, "", err
			}
			outBytes := outBuf.Bytes()
			totalBytes += int64(len(outBytes))
			if computeChecksum {
				cnt, err := api.PageCount(ctx, bytes.NewReader(outBytes), conf)
				if err != nil {
					return 0, 0, "", err
				}
				pages += cnt
				h.Write(outBytes)
			} else {
				pages += it.ManifestPages
			}
		}
		ck := ""
		if computeChecksum {
			ck = hex.EncodeToString(h.Sum(nil))
		}
		return pages, totalBytes, ck, nil
	}

	return 0, 0, "", fmt.Errorf("unsupported task %q", task)
}

func main() {
	listLibs := flag.Bool("list-libraries", false, "")
	task := flag.String("task", "", "")
	manifest := flag.String("manifest", "", "")
	suite := flag.String("suite", "", "")
	warmup := flag.Int("warmup", 1, "")
	iters := flag.Int("iters", 5, "")
	mode := flag.String("mode", "mem", "")
	_ = flag.String("library", "pdfcpu", "")
	corpusDir := flag.String("corpus-dir", "", "")
	flag.Parse()

	pdfcpuVer := getPdfcpuVersion()
	if *listLibs {
		catalog := map[string]any{
			"ecosystem": "go",
			"runtime":   runtime.Version(),
			"libraries": []map[string]any{
				{
					"library":   "pdfcpu",
					"version":   pdfcpuVer,
					"available": true,
					"tasks":     []string{"merge", "split", "rewrite"},
					"modes":     []string{"mem", "disk"},
				},
			},
		}
		b, _ := json.MarshalIndent(catalog, "", "  ")
		fmt.Println(string(b))
		return
	}

	api.DisableConfigDir()
	conf := model.NewDefaultConfiguration()
	conf.ValidationMode = model.ValidationRelaxed

	items, err := loadCorpus(*manifest, *suite, *corpusDir, *mode)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}

	var inputBytes int64
	for _, it := range items {
		inputBytes += it.Size
	}

	for w := 0; w < *warmup; w++ {
		if _, _, _, err := runOnce(*task, *mode, items, conf, false); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
	}

	timingsUs := make([]float64, *iters)
	for i := 0; i < *iters; i++ {
		t0 := time.Now()
		if _, _, _, err := runOnce(*task, *mode, items, conf, false); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		dt := time.Since(t0)
		timingsUs[i] = float64(dt.Nanoseconds()) / 1000.0
	}

	peakRss := getPeakRssBytes()
	finalPages, finalBytes, finalChecksum, err := runOnce(*task, *mode, items, conf, true)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}

	sorted := append([]float64(nil), timingsUs...)
	sort.Float64s(sorted)
	n := len(sorted)
	var sum float64
	for _, v := range sorted {
		sum += v
	}
	meanUs := sum / float64(n)
	medianUs := sorted[n/2]
	if n%2 == 0 {
		medianUs = 0.5 * (sorted[n/2-1] + sorted[n/2])
	}
	p95Idx := int(math.Ceil(0.95*float64(n))) - 1
	if p95Idx < 0 {
		p95Idx = 0
	}
	if p95Idx >= n {
		p95Idx = n - 1
	}
	var varSum float64
	if n > 1 {
		for _, v := range sorted {
			d := v - meanUs
			varSum += d * d
		}
		varSum /= float64(n - 1)
	}
	sec := medianUs / 1_000_000.0
	mbps := 0.0
	pps := 0.0
	if sec > 0 {
		mbps = (float64(inputBytes) / (1024.0 * 1024.0)) / sec
		pps = float64(finalPages) / sec
	}

	out := benchOutput{
		SchemaVersion: 1,
		Library:       "pdfcpu",
		Version:       pdfcpuVer,
		Runtime:       runtime.Version(),
		Ecosystem:     "go",
		Task:          *task,
		Suite:         *suite,
		Mode:          *mode,
		InputBytes:    inputBytes,
		InputFiles:    len(items),
		IterationsUs:  timingsUs,
		Summary: summaryStats{
			MedianUs:    math.Round(medianUs*1000) / 1000,
			MeanUs:      math.Round(meanUs*1000) / 1000,
			P95Us:       math.Round(sorted[p95Idx]*1000) / 1000,
			StddevUs:    math.Round(math.Sqrt(varSum)*1000) / 1000,
			MinUs:       math.Round(sorted[0]*1000) / 1000,
			MaxUs:       math.Round(sorted[n-1]*1000) / 1000,
			MbPerSec:    math.Round(mbps*1000) / 1000,
			PagesPerSec: math.Round(pps*1000) / 1000,
		},
		PeakRssBytes: peakRss,
		Verification: verificationInfo{
			Pages:       finalPages,
			OutputBytes: finalBytes,
			Checksum:    finalChecksum,
		},
	}

	enc, _ := json.Marshal(out)
	fmt.Println(string(enc))
}
