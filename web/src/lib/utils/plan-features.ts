/** The API sends the features as a JSON array in a string. Other text is split at commas. */
export function parsePlanFeatures(features: string): string[] {
  try {
    const parsed: unknown = JSON.parse(features);
    if (Array.isArray(parsed)) return parsed.map(String);
  } catch {
    // Not JSON
  }
  return features.split(',').map((f) => f.trim()).filter(Boolean);
}
