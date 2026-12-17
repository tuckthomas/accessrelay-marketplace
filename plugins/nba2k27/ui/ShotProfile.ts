// The native profile store limits names to 80 UTF-16 code units. A programmatic
// default bypasses the input's maxLength, so reserve room for the suffix here.
export function suggestedCopyName(name: string) {
  const suffix = ' copy';
  return name.slice(0, 80 - suffix.length).replace(/[\uD800-\uDBFF]$/, '').trimEnd() + suffix;
}
