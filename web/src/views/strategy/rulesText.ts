/**
 * Indents a ruleset for reading. Only whitespace between JSON tokens changes: keys, strings and numbers come out
 * exactly as the author wrote them, which `JSON.stringify(JSON.parse(...))` would not do for a long number or a
 * repeated key. Text that is not JSON is returned as it is.
 */
export function indentRules(rules: string): string {
  try {
    JSON.parse(rules);
  } catch {
    return rules;
  }

  // A string, one structural character, or a run of anything else that is not whitespace (a number or a literal).
  const tokens = rules.match(/"(?:[^"\\]|\\.)*"|[{}[\],:]|[^\s{}[\],:"]+/g) ?? [];
  let depth = 0;
  let out = "";
  tokens.forEach((token, i) => {
    const line = () => `\n${"  ".repeat(depth)}`;
    if (token === "{" || token === "[") {
      depth += 1;
      out += token;
      if (tokens[i + 1] !== "}" && tokens[i + 1] !== "]") {
        out += line();
      }
    } else if (token === "}" || token === "]") {
      depth -= 1;
      const empty = tokens[i - 1] === "{" || tokens[i - 1] === "[";
      out += empty ? token : line() + token;
    } else if (token === ",") {
      out += token + line();
    } else {
      out += token === ":" ? ": " : token;
    }
  });
  return out;
}
