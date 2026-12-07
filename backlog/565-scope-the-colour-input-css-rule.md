# 565 Scope the colour input CSS rule to Settings

As a maintainer, I want the input[type=color] style limited to the Settings panel, so that it cannot change colour inputs added elsewhere.

Category: ui

## What

Move the global input[type="color"] rule in app.css under .settings-panel and update DesktopSourceTests that check the global input rules.

## Why

Review of job 579 (#562): the rule is global but only the theme editor uses it.
