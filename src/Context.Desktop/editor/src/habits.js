// Habit ticks (job 1182): the {{habits}} line of a daily note and the habits .NET sends for it (setHabits). DOM-free;
// the document and the saved Markdown never change by it: the ticks live in the graph's habits.json.

// The token a daily note's line holds, alone, to show the habits there.
export const HabitsToken = "{{habits}}";

// The most habits a widget draws, the longest name and problem text it takes (.NET sends at most 30 names of at most
// 60 characters and one fixed problem text).
const MaxHabits = 200;
const MaxNameLength = 60;
const MaxProblemLength = 200;

// A habit's id: h, then 1 to 9 digits without a leading zero (HabitStore.IsId).
const habitId = /^h[1-9][0-9]{0,8}$/;

// True when a textblock's text is the habits line: only {{habits}}, with any spaces around it.
export function isHabitsLine(text) {
  return typeof text === "string" && text.trim() === HabitsToken;
}

// The first textblock of doc whose text is the habits line, outside code blocks, as { pos, node }, or null. textOf
// gives a textblock's text (the view's blockText).
export function habitsBlock(doc, textOf) {
  let found = null;
  doc.descendants((node, pos) => {
    if (found !== null || node.type.spec.code) {
      return false;
    }
    if (node.isTextblock) {
      if (isHabitsLine(textOf(node))) {
        found = { pos, node };
      }
      return false;
    }
    return true;
  });
  return found;
}

// The habits from setHabits' JSON: { habits: [{ id, name, ticked }] } or { problem } as .NET builds them
// (HabitsView.WidgetJson), or null for anything else (nothing is drawn then).
export function readHabits(json) {
  let value;
  try {
    value = JSON.parse(String(json));
  } catch {
    return null;
  }
  if (value === null || typeof value !== "object" || Array.isArray(value)) {
    return null;
  }
  if (typeof value.problem === "string") {
    return { problem: value.problem.slice(0, MaxProblemLength) };
  }
  if (!Array.isArray(value.habits) || value.habits.length > MaxHabits) {
    return null;
  }
  const habits = [];
  for (const habit of value.habits) {
    if (habit === null || typeof habit !== "object" || typeof habit.id !== "string" || !habitId.test(habit.id)
      || typeof habit.name !== "string" || habit.name.length === 0 || habit.name.length > MaxNameLength
      || typeof habit.ticked !== "boolean") {
      return null;
    }
    habits.push({ id: habit.id, name: habit.name, ticked: habit.ticked });
  }
  return { habits };
}
