import { describe, expect, it } from 'vitest';

import { paymentFormSchema } from '@/lib/validations/subscription';

const accepts = (cardNumber: string) =>
  paymentFormSchema.safeParse({ cardNumber, expiry: '12/30', cvv: '123' }).success;

describe('paymentFormSchema', () => {
  it.each(['4242424242424242', '4000000000000002', '5555555555554444'])(
    'Kart numarası — geçerli (%s) — kabul edilir',
    (cardNumber) => expect(accepts(cardNumber)).toBe(true)
  );

  // The API runs the same checksum and would answer 400
  it.each(['1234567890123456', '4242424242424241', '424242424242424', ''])(
    'Kart numarası — geçersiz (%s) — reddedilir',
    (cardNumber) => expect(accepts(cardNumber)).toBe(false)
  );
});
