import js from "@eslint/js";
import globals from "globals";

export default [
  js.configs.recommended,
  {
    files: ["**/*.js", "**/*.cjs"],
    languageOptions: {
      ecmaVersion: 2020,
      sourceType: "script",
      globals: globals.node,
    },
    rules: {
    },
  },
  {
    files: ["**/*.mjs"],
    languageOptions: {
      ecmaVersion: 2022,
      sourceType: "module",
      globals: globals.node,
    },
  },
  {
    files: ["servers/**/*.cjs"],
    rules: {
      "no-console": "off",
      "no-unused-vars": "warn",
    },
  },
];
