import js from "@eslint/js";
import globals from "globals";
import reactHooks from "eslint-plugin-react-hooks";
import reactRefresh from "eslint-plugin-react-refresh";
import jsxA11y from "eslint-plugin-jsx-a11y";
import tseslint from "typescript-eslint";
import eslintConfigPrettier from "eslint-config-prettier";
import { defineConfig, globalIgnores } from "eslint/config";
import fieldRowLayout from "./eslint-rules/field-row-layout.js";

// Flat config replaces a rule's options wholesale, so blocks that narrow a
// rule to some files repeat the shared entries from these constants.
const restrictedImportPaths = [
  {
    name: "@tanstack/react-query",
    importNames: ["useMutation"],
    message:
      "Use useSessionMutation from @/hooks/useSessionMutation so mutations end with the session.",
  },
  { name: "axios", message: "Use the generated client from @/lib/api-client." },
];
const namedExportSelectors = [
  {
    selector: "ExportDefaultDeclaration",
    message: "Use a named export.",
  },
  {
    selector: "ExportSpecifier[exported.name='default']",
    message: "Use a named export.",
  },
];

export default defineConfig([
  globalIgnores(["dist", "src/generated"]),
  {
    files: ["**/*.{ts,tsx}"],
    extends: [
      js.configs.recommended,
      tseslint.configs.recommended,
      reactHooks.configs.flat.recommended,
      reactRefresh.configs.vite,
      jsxA11y.flatConfigs.recommended,
    ],
    languageOptions: {
      ecmaVersion: 2020,
      globals: globals.browser,
    },
    plugins: {
      // Repo-local rules live in ./eslint-rules.
      local: { rules: { "field-row-layout": fieldRowLayout } },
    },
    rules: {
      "@typescript-eslint/no-unused-vars": [
        "error",
        { argsIgnorePattern: "^_", varsIgnorePattern: "^_" },
      ],
      // Field rows must wrap rather than shrink, so inputs can't overlap.
      "local/field-row-layout": "error",
    },
  },
  {
    // Canonical transport and mutation paths (docs/request-errors.md,
    // docs/query-invalidation.md). Tests may still stub or call these directly.
    files: ["src/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}", "src/test/**"],
    rules: {
      "no-restricted-globals": [
        "error",
        {
          name: "fetch",
          message:
            "Use the generated client from @/lib/api-client so auth refresh, session cancellation and error normalisation apply.",
        },
      ],
      "no-restricted-imports": ["error", { paths: restrictedImportPaths }],
    },
  },
  {
    // Server interactions live in src/hooks (docs/request-errors.md), so pages
    // and components reach the API only through a hook or a hook-file fetcher.
    files: ["src/pages/**/*.{ts,tsx}", "src/components/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}"],
    rules: {
      "no-restricted-imports": [
        "error",
        {
          paths: [
            ...restrictedImportPaths,
            {
              name: "@/lib/api-client",
              importNames: ["client"],
              message:
                "Call the API from a hook in src/hooks; pages and components use that hook.",
            },
          ],
        },
      ],
    },
  },
  {
    // Prefer named exports (docs/coding-standards.md). React.lazy adapts a
    // named export with `.then((m) => ({ default: m.X }))`. Tool configs that
    // need a default export live outside src.
    files: ["src/**/*.{ts,tsx}"],
    rules: { "no-restricted-syntax": ["error", ...namedExportSelectors] },
  },
  {
    // Query keys come from the queryKeys factory (docs/query-invalidation.md),
    // so a read and the writes that repair it cannot drift apart.
    files: ["src/**/*.{ts,tsx}"],
    ignores: [
      "**/*.test.{ts,tsx}",
      "src/test/**",
      "src/lib/query-invalidation.ts",
    ],
    rules: {
      "no-restricted-syntax": [
        "error",
        ...namedExportSelectors,
        {
          selector:
            "Property[key.name='queryKey'] > ArrayExpression, Property[key.name='queryKey'] > ConditionalExpression > ArrayExpression",
          message:
            "Use a queryKeys entry from @/lib/query-invalidation instead of an inline query key.",
        },
        {
          // A queryFn that takes no context cannot forward TanStack's abort
          // signal, so a cancelled or superseded query keeps its request alive.
          // An unused `{ signal }` is caught by no-unused-vars.
          selector:
            "Property[key.name='queryFn'] > :matches(ArrowFunctionExpression, FunctionExpression)[params.length=0]",
          message:
            "Accept `{ signal }` in queryFn and pass it to the client call so cancellation reaches the request.",
        },
      ],
    },
  },
  {
    // The transport itself and the session-scoped mutation wrapper.
    files: ["src/lib/api-client.ts", "src/lib/token-refresh.ts"],
    rules: { "no-restricted-globals": "off" },
  },
  {
    files: ["src/hooks/useSessionMutation.ts"],
    rules: { "no-restricted-imports": "off" },
  },
  {
    files: ["src/components/ui/**/*.{ts,tsx}"],
    rules: {
      "react-refresh/only-export-components": "off",
    },
  },
  eslintConfigPrettier,
]);
