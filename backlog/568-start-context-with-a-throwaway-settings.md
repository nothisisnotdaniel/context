# 568 Start Context with a throwaway settings folder for visual checks

As the factory builder, I want to start Context with a separate, throwaway settings and data folder, so that I can check a change in every theme without changing the user's saved settings.

Category: test

## What

Add a way (for example an environment variable naming a folder) to start Context.Desktop with its settings, themes and data read from and written to that folder instead of the user's own. Without it the app behaves as today. Add a line to Context CLAUDE.md on how a builder uses it to check a change in every theme.

## Why

Jobs 575, 577, 579 and 581 all skipped the in-app theme check, because switching themes would change the user's saved theme; visual bugs such as #566 then reach the user.
