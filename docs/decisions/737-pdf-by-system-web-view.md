# 737 PDFs are made by the system's web view

Status: done (backlog item #339, job 1063)
From: Context #339, 2026-12-27

## Context

Share should offer a PDF (#339). The window library exposes no PDF export, a PDF package is a heavy dependency that would need its own layout, and the browser's print dialog is an extra step each time.

## Decision

Context makes PDFs with its own small call into the web view that macOS and Windows ship, from the same HTML that Share writes. No PDF package is added.
