CXX ?= g++
CXXFLAGS ?= -O3 -std=c++17 -Wall -Wextra
QPDF_CFLAGS := $(shell pkg-config --cflags libqpdf)
QPDF_LIBS := $(shell pkg-config --libs libqpdf)

all: qpdf-runner

qpdf-runner: main.cpp
	$(CXX) $(CXXFLAGS) $(QPDF_CFLAGS) main.cpp -o qpdf-runner $(QPDF_LIBS)

clean:
	rm -f qpdf-runner
