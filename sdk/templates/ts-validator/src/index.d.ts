declare module "main" {
  export function validate(): I32;
}

declare module "extism:host" {
  interface user {
    get_context(): I64;
  }
}
