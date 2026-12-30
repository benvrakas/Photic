// NVIDIA's library must not be called from two threads at once.
#pragma once
#include <mutex>
std::mutex& NgxLock();                          // in upscale.cpp
