CXX ?= g++
CXXFLAGS ?= -O3 -std=c++17 -Wall -Wextra
POPPLER_CFLAGS := $(shell pkg-config --cflags poppler-cpp)
POPPLER_LIBS := $(shell pkg-config --libs poppler-cpp)

all: poppler-runner

poppler-runner: main.cpp
	$(CXX) $(CXXFLAGS) $(POPPLER_CFLAGS) main.cpp -o poppler-runner $(POPPLER_LIBS)

clean:
	rm -f poppler-runner
