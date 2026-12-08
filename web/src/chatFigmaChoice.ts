// Spec: 09_CHAT_AND_ACTIONS. Recognize explicit instructions to omit Figma rather than guessing from a mention.

/** Matches explicit source opt-outs, not questions or incidental mentions of Figma. */
export function omitFigma(text: string) {
  const normalized = text.normalize('NFD').replace(/\p{M}/gu, '').trim().toLowerCase()
  return /(?:^|[.!;,\n]\s*)(?:fa-l\s+)?fara(?:\s+sa\s+te\s+uiti\s+in)?\s+figma[.!]*$/.test(normalized)
    || /\bnu\s+(?:folosi(?:m)?|facem\s+cu|ne\s+uitam\s+in)\s+figma(?:\s+momentan)?[.!]*$/.test(normalized)
    || /(?:^|[.!;,\n]\s*)(?:(?:please\s+)?(?:skip|don't use|do not use)\s+figma(?:\s+for\s+now)?|(?:continue\s+)?without\s+figma)[.!]*$/.test(normalized)
}
