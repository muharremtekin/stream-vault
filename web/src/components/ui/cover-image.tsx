'use client';

import { useState } from 'react';
import type { ReactNode } from 'react';

import Image from 'next/image';

import { cn } from '@/lib/utils/cn';

interface CoverImageProps {
  src?: string | null;
  alt: string;
  sizes: string;
  isPriority?: boolean;
  className?: string;
  /** Shown when there is no address or the image does not load */
  fallback?: ReactNode;
}

/** Fills its parent, which must be positioned. */
export function CoverImage({
  src,
  alt,
  sizes,
  isPriority = false,
  className,
  fallback = <div className="absolute inset-0 bg-gradient-to-br from-primary/20 to-muted" />,
}: CoverImageProps) {
  const [failedSrc, setFailedSrc] = useState<string | null>(null);

  if (!src || src === failedSrc) return fallback;

  return (
    <Image
      src={src}
      alt={alt}
      fill
      sizes={sizes}
      priority={isPriority}
      className={cn('object-cover', className)}
      onError={() => setFailedSrc(src)}
    />
  );
}
