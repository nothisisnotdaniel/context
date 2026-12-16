// Job 689: stands in for linkify-it in the bundle (build.mjs aliases it here). markdown-it always runs `new LinkifyIt()`
// in its constructor, and linkify-it then builds regexes of 13 to 19 KB with `new RegExp` while the bundle loads, the
// slowest step of the load; under heavy load Jint's regex timeout stopped it in the bundle tests. Every parser here
// runs with linkify off, so markdown-it never calls these methods; each finds no link, as linkify-it would when off.
export default class LinkifyOff {
  add() {
    return this;
  }

  set() {
    return this;
  }

  tlds() {
    return this;
  }

  pretest() {
    return false;
  }

  test() {
    return false;
  }

  testSchemaAt() {
    return 0;
  }

  match() {
    return null;
  }

  matchAtStart() {
    return null;
  }

  normalize() {}
}
