/**
 * Stringify a loosely-typed JSON value (API payloads may use camelCase or
 * PascalCase and are not guaranteed to match their declared types).
 * Primitives are converted with String(); null/undefined/objects use the fallback.
 */
export function asString(value: unknown, fallback: string): string {
  return typeof value === "string" ||
    typeof value === "number" ||
    typeof value === "boolean"
    ? String(value)
    : fallback;
}
