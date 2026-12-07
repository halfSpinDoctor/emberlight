#!/bin/bash
cd "$(dirname "$0")" && swiftc -O -o coremllab main.swift
