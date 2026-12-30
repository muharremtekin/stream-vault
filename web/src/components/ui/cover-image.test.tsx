import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';

import { CoverImage } from '@/components/ui/cover-image';

const renderCover = (src?: string) => (
  <CoverImage src={src} alt="Dune" sizes="100px" fallback={<p>no cover</p>} />
);

afterEach(cleanup);

describe('CoverImage', () => {
  it('Kapak — görsel yüklenemez — yedek gösterilir', () => {
    render(renderCover('https://example.com/a.jpg'));

    fireEvent.error(screen.getByRole('img', { name: 'Dune' }));

    expect(screen.getByText('no cover')).toBeTruthy();
    expect(screen.queryByRole('img')).toBeNull();
  });

  it('Kapak — adres yok — yedek gösterilir', () => {
    render(renderCover(''));

    expect(screen.getByText('no cover')).toBeTruthy();
  });

  it('Kapak — hatadan sonra adres değişir — yeni görsel denenir', () => {
    const { rerender } = render(renderCover('https://example.com/a.jpg'));
    fireEvent.error(screen.getByRole('img', { name: 'Dune' }));

    rerender(renderCover('https://example.com/b.jpg'));

    expect(screen.getByRole('img', { name: 'Dune' })).toBeTruthy();
  });
});
