declare module "main" {
  export function validate(): I32;
  export function noop(): I32;
  export function spin(): I32;
  export function trap(): I32;
  export function entropy(): I32;
}

declare module "extism:host" {
  interface user {
    read_party(ptr: I64): I64;
    report_progress(ptr: I64): void;
  }
}
