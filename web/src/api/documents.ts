import type { DocumentStatus, TypedError } from '../contracts/types';

/**
 * What `POST /attachments/content` answers for stored bytes (spec docs/specs/file-upload.md FU1, FU2): the content
 * reference to name in `attachment.add`. The media type is decided from the bytes and the name is cleaned by the server;
 * the browser's own type and name are never sent on.
 */
export interface UploadedContent {
  /** Lowercase hex SHA-256 of the bytes. */
  sha256: string;
  /** Bytes. */
  length: number;
  mediaType: string;
  fileName: string;
  /** True when the company already had these bytes (200 instead of 201). */
  duplicate: boolean;
}

/** An upload's outcome: stored, or refused by the route with its typed error (`attachment.too-large`, …). */
export type UploadOutcome = { ok: true; content: UploadedContent } | { ok: false; error: TypedError };

/**
 * What the record view asks the server about rendered documents and attachment content (spec documents D42, D43).
 * `HttpApiClient` implements it next to `ApiClient`.
 */
export interface DocumentsClient {
  /** GET /documents/{documentType}/{number} — the PDF's status; null when no such posted document (404). */
  getDocumentStatus(documentType: string, number: string, companyId: string): Promise<DocumentStatus | null>;
  /** GET /attachments/{attachmentId}/content — the stored bytes, exactly as stored. */
  downloadAttachment(attachmentId: string, companyId: string): Promise<Blob>;
  /**
   * POST /attachments/content (multipart field `file`) — stores the file's bytes in the company (spec file-upload FU1).
   * `onProgress(sent, total)` reports the upload as it goes. A refusal resolves `{ ok: false, error }`; a transport
   * failure rejects. Optional: a client without it cannot upload, and the screens offer no upload.
   */
  uploadAttachmentContent?(file: File, companyId: string, onProgress?: (sent: number, total: number) => void): Promise<UploadOutcome>;
}

/** True when the client also serves documents (`HttpApiClient` does; a test double may not). */
export function isDocumentsClient(client: unknown): client is DocumentsClient {
  const c = client as Partial<DocumentsClient> | null;
  return typeof c?.getDocumentStatus === 'function' && typeof c.downloadAttachment === 'function';
}
