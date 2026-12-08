# 566 Readable text in Cream cards (todos, right sidebar)

As a Cream or Dim Cream user, I want the todo and right-sidebar text to be dark on the cream cards, so that I can read it.

Category: bug

## What

In Cream, body sets color: var(--text), which resolves to the frame text (#e5e5e7) because body sits on the dark frame. The card regions (.current-region, .todos-region, .dialog) redefine --text as dark but never set color again, so every element inside without its own colour rule (todo text, plain right-sidebar text) inherits the light frame colour and is nearly invisible on the cream card. Give the card regions their own color: var(--text), and the frame parts inside them (top bar, collapsed right rail) theirs too, so the text colour follows the region it is drawn in. This must hold for Cream, Dim Cream and any custom theme built on Cream.

## Why

The user reported the todo text is unreadable in Cream and Dim Cream; the cause is the inherited colour, not a missing setting.
