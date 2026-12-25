import { NextRequest, NextResponse } from "next/server";

// 2C2P may return via POST. Never accept status, price or payment details from a redirect.
function returnToResult(req: NextRequest) {
  const target = new URL("/result", req.url);
  const invoice = req.nextUrl.searchParams.get("invoiceNo");
  if (invoice) target.searchParams.set("invoiceNo", invoice);
  return NextResponse.redirect(target, 303);
}
export const POST = returnToResult;
export const GET = returnToResult;
