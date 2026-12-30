import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { CastInput } from '@/components/admin/cast-input';

vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));

afterEach(cleanup);

function ControlledCastInput({ names }: { names: string[] }) {
  const [cast, setCast] = useState(names.map((name) => ({ name, role: '' })));
  return (
    <CastInput
      value={cast}
      onChange={(next) => setCast(next.map(({ name, role }) => ({ name, role })))}
    />
  );
}

const nameInputs = () => screen.getAllByPlaceholderText<HTMLInputElement>('castName');

describe('CastInput', () => {
  it('CastInput — member removed — remaining rows keep their inputs', () => {
    render(<ControlledCastInput names={['Ada', 'Grace', 'Linus']} />);
    const [, grace, linus] = nameInputs();

    fireEvent.click(screen.getAllByRole('button', { name: 'removeCast' })[0]);

    expect(nameInputs()).toEqual([grace, linus]);
  });

  it('CastInput — member added — existing rows keep their inputs', () => {
    render(<ControlledCastInput names={['Ada']} />);
    const [ada] = nameInputs();

    fireEvent.click(screen.getByRole('button', { name: 'addCast' }));

    expect(nameInputs()).toHaveLength(2);
    expect(nameInputs()[0]).toBe(ada);
  });
});
