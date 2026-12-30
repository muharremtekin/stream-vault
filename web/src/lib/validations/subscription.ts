import { z } from 'zod';

/** 16 digits with a valid Luhn checksum, which the API checks too. */
export function isValidCardNumber(cardNumber: string): boolean {
  if (!/^\d{16}$/.test(cardNumber)) return false;

  const sum = [...cardNumber].reduce((total, char, index) => {
    const digit = Number(char) * (index % 2 === 0 ? 2 : 1);
    return total + (digit > 9 ? digit - 9 : digit);
  }, 0);
  return sum % 10 === 0;
}

export const paymentFormSchema = z.object({
  cardNumber: z
    .string()
    .min(1, 'Card number is required')
    .refine(isValidCardNumber, 'Enter a valid 16-digit card number'),
  expiry: z
    .string()
    .min(1, 'Expiry date is required')
    .regex(/^(0[1-9]|1[0-2])\/\d{2}$/, 'Must be in MM/YY format'),
  cvv: z
    .string()
    .min(1, 'CVV is required')
    .regex(/^\d{3,4}$/, 'CVV must be 3 or 4 digits'),
});

export type PaymentFormData = z.infer<typeof paymentFormSchema>;
