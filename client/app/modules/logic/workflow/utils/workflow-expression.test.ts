import { describe, expect, it } from "vitest";
import {
  EXPRESSION_TARGET,
  buildFieldReference,
} from "@/modules/logic/workflow/components/node-inspector/shared/input-panel/utils/field-reference.util";
import {
  isResolvableExpression,
  tokenizeExpressions,
  type ExpressionToken,
} from "@/modules/logic/workflow/utils/workflow-expression";

const NODE_NAMES: ReadonlySet<string> = new Set(["Webhook", "HTTP Request"]);

type Part = { text: string; valid?: boolean };

/** The text split as the highlighter renders it: plain parts (no `valid`) and tokens. */
const parts = (text: string, names: ReadonlySet<string> = NODE_NAMES): Part[] => {
  const result: Part[] = [];
  let cursor = 0;
  for (const token of tokenizeExpressions(text)) {
    if (token.start > cursor) result.push({ text: text.slice(cursor, token.start) });
    result.push({ text: token.raw, valid: isResolvableExpression(token, names) });
    cursor = token.end;
  }
  if (cursor < text.length) result.push({ text: text.slice(cursor) });
  return result;
};

/** The colour of each token in `text`. */
const colours = (text: string, names?: ReadonlySet<string>) =>
  parts(text, names)
    .filter((part) => part.valid !== undefined)
    .map((part) => (part.valid ? "green" : "red"));

/** The colour of a text that must hold exactly one token. */
const colour = (text: string, names?: ReadonlySet<string>) => {
  const result = colours(text, names);
  expect(result).toHaveLength(1);
  return result[0];
};

describe("workflow-expression: §7 examples", () => {
  it.each<[number, string, string[]]>([
    [1, "{{$json.output.headers.x-blocks-keyy}}", ["green"]],
    [2, "{{ $json.body }} and {{$json[0].a b}}", ["green", "green"]],
    [3, '{{$json.output["x-id"]}}', ["red"]],
    [4, '{{$node["HTTP Request"].json.output.ids[0]}}', ["green"]],
    [4, '{{$node["http request"].json.output.ids[0]}}', ["red"]],
    [5, '{{$node["Webhook"].json.input.x}}', ["red"]],
    [5, '{{$node["Webhook"].json.output.}}', ["red"]],
    [6, "{{$VAR.db:host}}", ["green"]],
    [6, "{{ $VAR.db }}", ["red"]],
    [6, "{{$VAR.a b}}", ["red"]],
    [7, "{{$context.Input}}", ["green"]],
    [7, "{{$context}}", ["red"]],
    [8, "{{json.output.x}}", ["red"]],
    [8, "{{ }}", ["red"]],
    [8, "{{$foo}}", ["red"]],
    [9, "{{$json.items[2147483648]}}", ["red"]],
    [9, "{{$json.items[007]}}", ["green"]],
    [10, "{{}}", []],
    [10, "{{$json.x", []],
    [10, "{$json.x}", []],
    [11, "{{{$json.x}}}", ["green"]],
    [12, "{{$json.\nx}}", ["green"]],
  ])("row %i: %j", (_row, text, expected) => {
    expect(colours(text)).toEqual(expected);
  });

  it("row 11: the outer braces stay plain around the innermost token", () => {
    expect(parts("{{{$json.x}}}")).toEqual([{ text: "{" }, { text: "{{$json.x}}", valid: true }, { text: "}" }]);
  });

  it("row 12: one token spans both lines", () => {
    const [token] = tokenizeExpressions("a {{$json.\nx}} b");
    expect(token).toEqual({ start: 2, end: 14, raw: "{{$json.\nx}}", expr: "$json.\nx" });
  });
});

describe("workflow-expression: happy path", () => {
  it("H1: dotted names may hold -, space, @, : and non-ASCII letters", () => {
    for (const text of [
      "{{$json.output.headers.x-blocks-keyy}}",
      "{{$json.output.first name}}",
      "{{$json.output.user@mail}}",
      "{{$json.output.a:b}}",
      "{{$json.output.straße.名前}}",
      "{{$json.output.a]b}}",
    ]) {
      expect(colour(text), text).toBe("green");
    }
  });

  it("H2: the $json shorthand", () => {
    for (const text of ["{{$json}}", "{{$json.body}}", "{{$json[0]}}", "{{$json[0].a}}", "{{$json.}}"]) {
      expect(colour(text), text).toBe("green");
    }
  });

  it("H3: $json.output, with a dotted or indexed path", () => {
    for (const text of [
      "{{$json.output}}",
      "{{$json.output.a.b}}",
      "{{$json.output[0]}}",
      "{{$json.output[0].a}}",
      "{{$json.output.ids[1]}}",
      "{{$json.output.ids.[1]}}",
      "{{$json.output.}}",
    ]) {
      expect(colour(text), text).toBe("green");
    }
  });

  it("H4: $node with an existing name and a valid path", () => {
    for (const text of [
      '{{$node["Webhook"].json.output}}',
      '{{$node["Webhook"].json.output.body.ids[1]}}',
      '{{$node["Webhook"].json.output[0].a}}',
      '{{$node["HTTP Request"].json.output.x-y}}',
    ]) {
      expect(colour(text), text).toBe("green");
    }
  });

  it("H5: $context with a key", () => {
    expect(colour("{{$context.Input}}")).toBe("green");
    expect(colour("{{$context.a.b}}")).toBe("green");
  });

  it("H6: an exact {{$VAR.name}} token", () => {
    for (const text of ["{{$VAR.db}}", "{{$VAR.db:host}}", "{{$VAR.a.b_c-d}}", "{{$VAR.0}}"]) {
      expect(colour(text), text).toBe("green");
    }
  });

  it("H7: whitespace inside the braces around $json, $node and $context", () => {
    expect(colour("{{ $json.x }}")).toBe("green");
    expect(colour('{{  $node["Webhook"].json.output.x\t}}')).toBe("green");
    expect(colour("{{ $context.Input }}")).toBe("green");
    expect(tokenizeExpressions("{{ $json.x }}")[0].expr).toBe("$json.x");
  });

  it("H8: a token spanning a newline is coloured by the same rules", () => {
    expect(colour("{{$json.\nbody}}")).toBe("green");
    expect(colour("{{\n$json.body\n}}")).toBe("green");
    expect(colour('{{$node["Webhook"].json.output.\nbody}}')).toBe("red"); // .NET's "." stops at "\n"
  });

  it("H9: drag-generated expressions are green when their keys are expressible", () => {
    const direct = buildFieldReference(
      { segments: ["headers", "x-blocks-keyy"], nodeName: "Webhook", isDirectParent: true, itemIndex: 0, itemIsObject: true },
      EXPRESSION_TARGET,
    );
    const ancestor = buildFieldReference(
      { segments: ["body", "ids", 1], nodeName: "Webhook", isDirectParent: false, itemIndex: 0, itemIsObject: true },
      EXPRESSION_TARGET,
    );
    const whole = buildFieldReference(
      { segments: [], nodeName: "HTTP Request", isDirectParent: false, itemIndex: 0, itemIsObject: true },
      EXPRESSION_TARGET,
    );
    expect(direct).toBe("{{$json.output.headers.x-blocks-keyy}}");
    for (const text of [direct, ancestor, whole]) expect(colour(text), text).toBe("green");
  });

  it("H10: each token is coloured on its own and the text between stays plain", () => {
    expect(parts('a {{$json.x}} b {{$foo}} {{$node["Webhook"].json.output}}c')).toEqual([
      { text: "a " },
      { text: "{{$json.x}}", valid: true },
      { text: " b " },
      { text: "{{$foo}}", valid: false },
      { text: " " },
      { text: '{{$node["Webhook"].json.output}}', valid: true },
      { text: "c" },
    ]);
  });

  it("H11: a $node token follows the given name set", () => {
    const text = '{{$node["Webhook"].json.output.x}}';
    expect(colour(text, new Set(["Webhook"]))).toBe("green");
    expect(colour(text, new Set(["Hook"]))).toBe("red");
  });
});

describe("workflow-expression: critical path", () => {
  it("C1: quoted bracket keys are red", () => {
    for (const text of ['{{$json.output["k"]}}', "{{$json['k']}}", '{{$node["Webhook"].json.output["k"]}}']) {
      expect(colour(text), text).toBe("red");
    }
  });

  it("C2: empty, signed, spaced, non-numeric, unclosed or too large indexes are red", () => {
    for (const text of [
      "{{$json.items[]}}",
      "{{$json.items[-1]}}",
      "{{$json.items[+1]}}",
      "{{$json.items[ 0 ]}}",
      "{{$json.items[a]}}",
      "{{$json.items[1.5]}}",
      "{{$json.items[0}}",
      "{{$json.items[٣]}}",
      "{{$json.items[2147483648]}}",
      "{{$json.items[99999999999999999999]}}",
    ]) {
      expect(colour(text), text).toBe("red");
    }
    expect(colour("{{$json.items[2147483647]}}")).toBe("green");
  });

  it("C3: $node needs .json.output and a non-empty path after a dot", () => {
    for (const text of [
      '{{$node["Webhook"].json.input.x}}',
      '{{$node["Webhook"].json}}',
      '{{$node["Webhook"].json.x}}',
      '{{$node["Webhook"].json.output.}}',
      '{{$node["Webhook"].json.outputx}}',
      "{{$node['Webhook'].json.output}}",
      "{{$node}}",
      "{{$nodes.x}}",
    ]) {
      expect(colour(text), text).toBe("red");
    }
  });

  it("C4: $node with an unknown name, or one differing only in case, is red", () => {
    expect(colour('{{$node["Missing"].json.output.x}}')).toBe("red");
    expect(colour('{{$node["webhook"].json.output.x}}')).toBe("red");
    expect(colour('{{$node[" Webhook"].json.output.x}}')).toBe("red");
  });

  it("C5: $VAR with inner whitespace or a character outside [A-Za-z0-9._:-] is red", () => {
    for (const text of ["{{ $VAR.db }}", "{{$VAR.db }}", "{{$VAR.a b}}", "{{$VAR.a/b}}", "{{$VAR.ä}}", "{{$VAR.}}"]) {
      expect(colour(text), text).toBe("red");
    }
  });

  it("C6: tokens without a known prefix are red", () => {
    for (const text of [
      "{{json.x}}",
      "{{json.output.x}}",
      "{{$foo}}",
      "{{ }}",
      "{{\n}}",
      "{{$jsonx}}",
      "{{$json_output}}",
      "{{$VAR}}",
      "{{$var.db}}",
      "{{VAR.db}}",
      "{{node_abc_main.x}}",
      "{{$items[0]}}",
    ]) {
      expect(colour(text), text).toBe("red");
    }
  });

  it("C7: {{}}, unclosed and single-brace text are not tokens", () => {
    for (const text of ["{{}}", "{{$json.x", "{$json.x}", "$json.x}}", "{{$json.x}", "{{a{b}}", "", "plain"]) {
      expect(tokenizeExpressions(text), text).toEqual([]);
    }
  });

  it("C8: $context without a dot and key is red", () => {
    for (const text of ["{{$context}}", "{{$contextX}}", "{{$context.}}", "{{$contextX.y}}"]) {
      expect(colour(text), text).toBe("red");
    }
  });

  it("C9: only node.name counts; the caller passes names only", () => {
    // The highlighter builds the set from `node.name`, so a label is simply not in it.
    expect(colour('{{$node["Label"].json.output}}', new Set(["Webhook"]))).toBe("red");
  });

  it("C13: three or more braces tokenize as the server's regex does", () => {
    expect(parts("{{{{$json.x}}}}")).toEqual([
      { text: "{{" },
      { text: "{{$json.x}}", valid: true },
      { text: "}}" },
    ]);
    expect(parts("{{{$json.x}}")).toEqual([{ text: "{" }, { text: "{{$json.x}}", valid: true }]);
    expect(parts("{{$json.x}}}")).toEqual([{ text: "{{$json.x}}", valid: true }, { text: "}" }]);
  });

  it("tokens never overlap and keep their positions", () => {
    const text = "x{{$json.a}}{{$json.b}}y";
    const tokens: ExpressionToken[] = tokenizeExpressions(text);
    expect(tokens.map((t) => [t.start, t.end])).toEqual([[1, 12], [12, 23]]);
    for (const token of tokens) expect(text.slice(token.start, token.end)).toBe(token.raw);
  });

  it("C10: 10,000 characters with 200 tokens and 200 node names in ≤ 5 ms median over 20 runs", () => {
    const names = new Set(Array.from({ length: 200 }, (_, i) => `Node ${i}`));
    const pieces = Array.from({ length: 200 }, (_, i) => {
      const kind = i % 4;
      if (kind === 0) return `{{$json.output.items[${i}].name-${i}}}`;
      if (kind === 1) return `{{$node["Node ${i}"].json.output.value.x}}`;
      if (kind === 2) return `{{$VAR.secret.${i}}}`;
      return `{{ $context.key${i} }}`;
    });
    const filler = "x".repeat(Math.floor((10_000 - pieces.join("").length) / pieces.length));
    const text = pieces.map((piece) => `${filler}${piece}`).join("").padEnd(10_000, "x");
    expect(text.length).toBe(10_000);

    const run = () => tokenizeExpressions(text).filter((token) => isResolvableExpression(token, names)).length;
    expect(tokenizeExpressions(text)).toHaveLength(200);
    expect(run()).toBe(200);
    for (let i = 0; i < 5; i++) run(); // warm-up

    const samples: number[] = [];
    for (let i = 0; i < 20; i++) {
      const started = performance.now();
      run();
      samples.push(performance.now() - started);
    }
    samples.sort((a, b) => a - b);
    const median = (samples[9] + samples[10]) / 2;
    expect(median, `C10 median ${median.toFixed(3)} ms`).toBeLessThanOrEqual(5);
  });
});
