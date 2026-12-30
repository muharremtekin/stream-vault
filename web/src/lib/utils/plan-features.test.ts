import { describe, expect, it } from 'vitest';

import { parsePlanFeatures } from '@/lib/utils/plan-features';

describe('parsePlanFeatures', () => {
  it('reads a JSON array string, commas inside an entry included', () => {
    expect(parsePlanFeatures('["Ad-supported","Mobile, tablet & computer"]')).toEqual([
      'Ad-supported',
      'Mobile, tablet & computer',
    ]);
  });

  it('splits other text at commas', () => {
    expect(parsePlanFeatures('HD, Downloads ,')).toEqual(['HD', 'Downloads']);
    expect(parsePlanFeatures('')).toEqual([]);
  });
});
