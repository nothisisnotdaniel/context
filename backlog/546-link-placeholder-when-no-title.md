# 546 Link placeholder when no title is found

As a user, I want a pasted link without a fetched title to become `[](<url>)`, so that I can type the title right away.

Category: feature

## What

When a link is pasted and no title is fetched (the setting is off, the fetch fails or the page has no title), the link is inserted as `[](<url>)` with the cursor between the brackets. The user types the title directly. When a title is fetched, it is used as before.

## Why

A bare URL has to be turned into a titled link by hand.

## Notes

Related: smart paste (#78).
