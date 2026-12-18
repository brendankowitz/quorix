import { defineConfig, globalIgnores } from "eslint/config";
import nextVitals from "eslint-config-next/core-web-vitals";
import nextTs from "eslint-config-next/typescript";

const eslintConfig = defineConfig([
  ...nextVitals,
  ...nextTs,
  {
    rules: {
      // Agent-written text is untrusted: it is rendered as React text only, never as HTML (INV-16).
      // These rules close the routes by which a string could become markup.
      "react/no-danger": "error",
      "react/no-danger-with-children": "error",
      "no-restricted-syntax": [
        "error",
        {
          selector: "MemberExpression[property.name=/^(innerHTML|outerHTML)$/]",
          message: "Do not write HTML strings into the DOM; render React text (INV-16).",
        },
        {
          selector: "CallExpression[callee.property.name=/^(insertAdjacentHTML|createContextualFragment|parseFromString|setHTMLUnsafe)$/]",
          message: "Do not parse strings as HTML (INV-16).",
        },
        {
          selector: "CallExpression[callee.object.name='document'][callee.property.name=/^(write|writeln)$/]",
          message: "document.write is forbidden (INV-16).",
        },
        {
          selector: "Property[key.name='dangerouslySetInnerHTML'], Property[key.value='dangerouslySetInnerHTML']",
          message: "dangerouslySetInnerHTML is forbidden, including via props objects, spreads and createElement (INV-16).",
        },
        {
          selector: "JSXAttribute[name.name='dangerouslySetInnerHTML']",
          message: "dangerouslySetInnerHTML is forbidden (INV-16).",
        },
        {
          selector: "MemberExpression[property.name='dangerouslySetInnerHTML']",
          message: "dangerouslySetInnerHTML is forbidden (INV-16).",
        },
      ],
      "no-restricted-imports": [
        "error",
        {
          paths: ["marked", "react-markdown", "markdown-it", "remark", "remark-html", "rehype-raw", "showdown", "dompurify", "isomorphic-dompurify", "sanitize-html", "html-react-parser"].map((name) => ({
            name,
            message: "Agent text is shown as plain text, never parsed as markdown or HTML (INV-16).",
          })),
        },
      ],
    },
  },
  globalIgnores([".next/**", "out/**", "build/**", "coverage/**", "playwright-report/**", "test-results/**", "next-env.d.ts"]),
]);

export default eslintConfig;
