import type { TypedError } from '../contracts/types';

// Spec docs/specs/invoice-logo-and-address.md increment B (#503): the company's logo, `POST` and `GET /documents/logo`.

/** The answer of `POST /documents/logo`. */
export interface CompanyLogoUploaded {
  /** Lowercase hex SHA-256 of the file. */
  sha256: string;
  length: number;
  mediaType: string;
  width: number;
  height: number;
  /** Whether the logo changed; false for the logo already in use and while the change waits for approval. */
  changed: boolean;
  /** The approval the change waits for (202), or null. */
  approvalId: string | null;
}

/** The logo now: the stored picture, null when the company has none (404 `company-logo.not-set`), or the server's refusal. */
export type CompanyLogoRead = { ok: true; logo: Blob | null } | { ok: false; error: TypedError };

/** An upload's outcome: 200 and 202, or the server's refusal, also the 500 `company-logo.content-damaged`. */
export type CompanyLogoUpload = { ok: true; uploaded: CompanyLogoUploaded } | { ok: false; error: TypedError };

/** What the company logo page asks the server. `HttpApiClient` implements it. */
export interface CompanyLogoClient {
  /** GET /documents/logo. A 401, a network failure or an answer without a typed error rejects. */
  getCompanyLogo(companyId: string): Promise<CompanyLogoRead>;
  /** POST /documents/logo with the file as the multipart field `file`. Rejects as `getCompanyLogo` does. */
  uploadCompanyLogo(file: File, companyId: string): Promise<CompanyLogoUpload>;
}

/** True when the client can read and upload the company's logo. */
export function isCompanyLogoClient(client: unknown): client is CompanyLogoClient {
  const c = client as Partial<CompanyLogoClient> | null;
  return typeof c?.getCompanyLogo === 'function' && typeof c.uploadCompanyLogo === 'function';
}

/** The picture of a waiting approval (#920): null when it no longer waits (404), or the server's refusal. */
export interface WaitingCompanyLogoClient {
  /** GET /documents/logo/approvals/{approvalId}. A 401, a network failure or an answer without a typed error rejects. */
  getWaitingCompanyLogo(approvalId: string, companyId: string): Promise<CompanyLogoRead>;
}

/** True when the client can read the picture of a waiting approval. */
export function isWaitingCompanyLogoClient(client: unknown): client is WaitingCompanyLogoClient {
  return typeof (client as Partial<WaitingCompanyLogoClient> | null)?.getWaitingCompanyLogo === 'function';
}
