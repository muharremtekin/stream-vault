import { describe, expect, it } from 'vitest';

import {
  buildEpisodeContentId,
  buildEpisodeWatchHref,
  parseEpisodeContentId,
  resolveCatalogReference,
} from '@/lib/utils/episode-content-id';

const SERIES_ID = '507f1f77bcf86cd799439011';

describe('episode content id', () => {
  it('episode identifiers round-trip and resolve to their parent series', () => {
    const contentId = buildEpisodeContentId(SERIES_ID, 2, 7);

    expect(contentId).toBe(`${SERIES_ID}_s2_e7`);
    expect(parseEpisodeContentId(contentId)).toStrictEqual({
      seriesId: SERIES_ID,
      seasonNumber: 2,
      episodeNumber: 7,
    });
    expect(resolveCatalogReference(contentId)).toStrictEqual({
      contentId: SERIES_ID,
      contentType: 'series',
      episode: {
        seriesId: SERIES_ID,
        seasonNumber: 2,
        episodeNumber: 7,
      },
    });
  });

  it('movie identifiers continue to resolve as movies', () => {
    expect(resolveCatalogReference(SERIES_ID)).toStrictEqual({
      contentId: SERIES_ID,
      contentType: 'movie',
      episode: null,
    });
  });

  it('malformed or zero-valued episode identifiers are rejected', () => {
    expect(parseEpisodeContentId(`${SERIES_ID}_s0_e1`)).toBeNull();
    expect(parseEpisodeContentId(`${SERIES_ID}_s1_e0`)).toBeNull();
    expect(parseEpisodeContentId(`not-an-object-id_s1_e1`)).toBeNull();
    expect(parseEpisodeContentId(`${SERIES_ID}_s1`)).toBeNull();
  });

  it('episode watch links retain the playback id and series type', () => {
    expect(buildEpisodeWatchHref(`${SERIES_ID}_s2_e7`, 'Finale & More')).toBe(
      `/watch/${SERIES_ID}_s2_e7?type=series&title=Finale+%26+More`
    );
  });
});
