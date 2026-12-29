import type { Metadata } from "next";
import "@fontsource-variable/manrope";
import "./globals.css";
import { FlaskConical, LockKeyhole } from "lucide-react";

export const metadata: Metadata = {
  title: "Rezerv | Checkout",
  description: "Singapore sandbox checkout",
};

export default function Layout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en">
      <body>
        <header>
          <div className="wrap flex items-center justify-between h-full">
            <div className="brand flex items-center gap-2">
              <svg
                width="34"
                height="34"
                viewBox="0 0 36 36"
                aria-hidden="true"
              >
                <rect width="36" height="36" rx="11" fill="#00b960" />
                <path
                  fill="#083133"
                  d="M9 8h13a7 7 0 0 1 0 14l6 6h-8l-7-8 3-4h6a1.5 1.5 0 0 0 0-3H9zM9 17h5l-5 11H4z"
                />
              </svg>
              Rezerv
            </div>
            <div className="flex gap-4 items-center">
              <span className="pill">
                <FlaskConical size={15} /> Sandbox
              </span>
              <span className="region hidden sm:inline-flex">
                Singapore · SGD
              </span>
            </div>
          </div>
        </header>
        <main className="wrap">{children}</main>
        <footer className="wrap flex items-center justify-center gap-2">
          <LockKeyhole size={14} /> Test payments only · No real charges
        </footer>
      </body>
    </html>
  );
}
