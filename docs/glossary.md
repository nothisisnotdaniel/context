# Glossary

Terms the code, the docs and the backlog use with one meaning. Grills add the terms they define.

- **Active pane:** in the split view (#729), the pane you last clicked or typed in. Opened pages go there, and the
  outline, More actions, Back/Forward and Mod+S act on it. It has a visible marker.
- **App folder:** the folder holding `graphs.json`, the settings and the `default` graph: `ApplicationData/Context`,
  or `CONTEXT_HOME` for the command line (#725).
- **AI budget:** the most a graph may spend on AI requests in one month, in US dollars.
- **AI cost log:** the file in a graph's folder that lists each AI request with date, feature, model, tokens and cost.
- **AI request:** one text sent to the Claude API after the user agreed to its exact text and model.
- **Backup:** one ZIP with a copy of a graph's data folder, without the calendar link and a few working files
  (record 739, [backup.md](backup.md)).
- **Changelog entry:** one small file with one or two plain sentences on what a job changed for the user, waiting to be
  collected into CHANGELOG.md at the next release (#527).
- **Open question:** a paragraph that starts with ?d: something to decide, numbered like a decision, with its options
  as list lines below.
- **Protected version:** a version of a note that Context never removes by itself.
- **Series:** all appointments with the same Uid, past and coming ones (#481). The list of earlier meeting notes also
  needs the same title (record 733).
