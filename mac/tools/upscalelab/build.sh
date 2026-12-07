#!/bin/bash
# Builds upscalelab. Compiling needs the macOS 26 SDK; running the ML parts needs macOS 26.
cd "$(dirname "$0")" && swiftc -O -o upscalelab main.swift
