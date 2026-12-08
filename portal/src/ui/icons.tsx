import type { ReactNode } from 'react';

// The package's own icons, drawn in the current text colour and hidden from assistive technology, since every icon
// sits beside words that say the same thing.

type IconProps = { readonly className?: string };

function Svg({ className, children }: IconProps & { readonly children: ReactNode }) {
  return (
    <svg className={className === undefined ? 'icon' : `icon ${className}`} viewBox="0 0 24 24" aria-hidden="true" focusable="false">
      {children}
    </svg>
  );
}

export function MarkIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <path d="M4 15c3.5-7.5 10.5-8 15-3.5" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" />
      <circle cx="18.5" cy="7" r="2.2" fill="currentColor" />
    </Svg>
  );
}

export function PausedIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <circle cx="12" cy="12" r="9" fill="none" stroke="currentColor" strokeWidth="2" />
      <path d="M10 8.5v7M14 8.5v7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
    </Svg>
  );
}

export function HeldIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <rect x="5" y="10.5" width="14" height="9.5" rx="2" fill="none" stroke="currentColor" strokeWidth="2" />
      <path d="M8.5 10.5V8a3.5 3.5 0 0 1 7 0v2.5" fill="none" stroke="currentColor" strokeWidth="2" />
    </Svg>
  );
}

export function QuoteIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <path d="M5 17V11.5C5 8.5 6.5 7 9 6.5M13 17V11.5c0-3 1.5-4.5 4-5" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
      <path d="M5 13h4v4H5zM13 13h4v4h-4z" fill="currentColor" />
    </Svg>
  );
}

export function ResumeIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <path d="M8 5.5v13l10-6.5z" fill="currentColor" />
    </Svg>
  );
}

export function StopIcon(props: IconProps) {
  return (
    <Svg {...props}>
      <rect x="6.5" y="6.5" width="11" height="11" rx="1.5" fill="currentColor" />
    </Svg>
  );
}
