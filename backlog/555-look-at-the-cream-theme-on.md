# 555 Look at every theme on screen

As the person who asked for the Cream theme and the card layout, I want to look at every theme once in the running app, so problems only visible on screen are found before release.

Category: ui

## What

Run Context and check System (light and dark), Light, Dark and Cream in turn, after the card layout (#554) is merged. In each theme check: the frame and the floating cards with the gaps between them, the flat left sidebar on the frame, the collapsed right rail, popovers and dialogs from the top bar, focus rings on the frame and on the cards (round checkboxes and round icon buttons included), pill buttons and tag chips, round todo checkboxes ticked and unticked, code blocks, and whether any icon or square button was wrongly reshaped into a pill. Note anything off as a new backlog item.

## Why

The builders and reviewers of job 575 (Cream) and job 577 (card layout) had no screen access, so they checked the themes from the CSS and the automated contrast tests only.

## Notes

Job 575 round 1 nits (review-ui, review-ux, review-code) and job 577 round 1 nits (review-ui, review-ux, review-code).
