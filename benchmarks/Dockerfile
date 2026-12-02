FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute

ENV DEBIAN_FRONTEND=noninteractive

# Native PDF libraries, CLI tools, compilers, Node.js, Java/Maven, hyperfine, time, and Python
RUN apt-get update && apt-get install -y --no-install-recommends \
    build-essential \
    clang \
    zlib1g-dev \
    pkg-config \
    libpoppler-cpp-dev \
    poppler-utils \
    qpdf \
    libqpdf-dev \
    mupdf-tools \
    openjdk-21-jdk-headless \
    maven \
    hyperfine \
    time \
    nodejs \
    npm \
    python3 \
    python3-venv \
    python3-pip \
    curl \
    ca-certificates \
    gnupg \
    tar \
    xz-utils \
 && rm -rf /var/lib/apt/lists/*

# Go toolchain (for pdfcpu runner & CLI)
ARG GO_VERSION=1.27.4
RUN ARCH="$(dpkg --print-architecture)" && \
    case "$ARCH" in \
      amd64) GO_ARCH="amd64" ;; \
      arm64) GO_ARCH="arm64" ;; \
      *) echo "Unsupported arch: $ARCH" && exit 1 ;; \
    esac && \
    curl -fsSL "https://go.dev/dl/go${GO_VERSION}.linux-${GO_ARCH}.tar.gz" | tar -C /usr/local -xzf -

ENV PATH="/usr/local/go/bin:/root/go/bin:/opt/bench-venv/bin:/opt/pdflexer-aot:${PATH}"

# Install pdfcpu CLI binary matching go.mod version
RUN go install github.com/pdfcpu/pdfcpu/cmd/pdfcpu@v0.16.4

# Python PDF libraries in an isolated venv
COPY benchmarks/runners/python/requirements.txt /tmp/requirements.txt
RUN python3 -m venv /opt/bench-venv && \
    pip install --no-cache-dir --upgrade pip && \
    pip install --no-cache-dir -r /tmp/requirements.txt

WORKDIR /work
COPY . /work

# 1. Build .NET steady-state polyglot runner
RUN dotnet restore benchmarks/runners/dotnet/PdfLexer.PolyglotBench.csproj -p:Configuration=Release && \
    dotnet build benchmarks/runners/dotnet/PdfLexer.PolyglotBench.csproj -c Release --no-restore

# 2. Publish NativeAOT PdfLexer runner & CLI
RUN dotnet restore benchmarks/runners/dotnet-aot/PdfLexer.AotBenchCli.csproj -p:Configuration=Release && \
    dotnet publish benchmarks/runners/dotnet-aot/PdfLexer.AotBenchCli.csproj -c Release -o /opt/pdflexer-aot --no-restore

# 3. Build C++ Poppler & qpdf runners
RUN make -C benchmarks/runners/cpp-poppler && \
    make -C benchmarks/runners/cpp-qpdf

# 4. Build Go pdfcpu runner
RUN cd benchmarks/runners/go-pdfcpu && go build -o pdfcpu-runner .

# 5. Install Node.js pdfjs-dist runner dependencies
RUN cd benchmarks/runners/node-pdfjs && npm install --no-audit --no-fund

# 6. Build Apache PDFBox 3.x runner
RUN cd benchmarks/runners/java-pdfbox && mvn -q -DskipTests package

ENTRYPOINT ["python3", "benchmarks/run.py"]
CMD ["--suites", "text-standard,text-large,merge-batch,merge-dedup,split-standard,images,rewrite", "--tasks", "text,words,merge,split,images,rewrite", "--modes", "mem,disk,cli", "--warmup", "2", "--iters", "5"]
