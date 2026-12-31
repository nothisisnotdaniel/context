# Security checklist

Security points of this project: a spec turns those that apply into ACs, and a build checks its diff against each.

- Cap the size and count of untrusted input (ZIP entries, replies, pasted text), and avoid regexes or loops that are quadratic on long lines.
- Before outside text (AI replies, mail, files) goes into a note, check it with the app's own parsers for private tags,
  decisions, todos, topic lines and links.
