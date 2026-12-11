declare module "main" {
  export function validate_deposit(): I32;
  export function probe_determinism(): I32;
  export function spin(): I32;
}

declare module "extism:host" {
  interface user {
    get_context(): I64;
    read_stream(ptr: I64): I64;
    report_progress(ptr: I64): void;
  }
}
