;; Minimal WASI preview1 probe module merged with deterministic_wasi.wasm for direct syscall verification (#179).
;; Formats 5 little-endian u64 values as 80 lowercase ASCII hex characters via Extism output_set.
(module
  (import "extism:host/env" "alloc" (func $alloc (param i64) (result i64)))
  (import "extism:host/env" "store_u8" (func $store_u8 (param i64 i32)))
  (import "extism:host/env" "output_set" (func $output_set (param i64 i64)))

  (import "wasi_snapshot_preview1" "clock_time_get" (func $clock_time_get (param i32 i64 i32) (result i32)))
  (import "wasi_snapshot_preview1" "random_get" (func $random_get (param i32 i32) (result i32)))
  (import "wasi_snapshot_preview1" "environ_sizes_get" (func $environ_sizes_get (param i32 i32) (result i32)))
  (import "wasi_snapshot_preview1" "fd_prestat_get" (func $fd_prestat_get (param i32 i32) (result i32)))
  (import "wasi_snapshot_preview1" "fd_read" (func $fd_read (param i32 i32 i32 i32) (result i32)))
  (import "wasi_snapshot_preview1" "proc_exit" (func $proc_exit (param i32)))

  (memory (export "memory") 1)

  (func $hex_char (param $nib i32) (result i32)
    (if (result i32) (i32.lt_u (local.get $nib) (i32.const 10))
      (then (i32.add (i32.const 48) (local.get $nib)))
      (else (i32.add (i32.const 87) (local.get $nib)))
    )
  )

  (func $write_u64_hex (param $out i64) (param $val i64)
    (local $i i32)
    (local $nib i32)
    (local.set $i (i32.const 0))
    (block $done
      (loop $loop
        (br_if $done (i32.ge_u (local.get $i) (i32.const 16)))
        (local.set $nib
          (i32.and
            (i32.wrap_i64 (i64.shr_u (local.get $val) (i64.mul (i64.extend_i32_u (i32.sub (i32.const 15) (local.get $i))) (i64.const 4))))
            (i32.const 15)))
        (call $store_u8 (i64.add (local.get $out) (i64.extend_i32_u (local.get $i))) (call $hex_char (local.get $nib)))
        (local.set $i (i32.add (local.get $i) (i32.const 1)))
        (br $loop)
      )
    )
  )

  ;; probe_syscalls: returns 80 ASCII hex chars (5 big-endian 16-hex-digit u64s):
  ;; [0..16]  clock_ns from clock_time_get
  ;; [16..32] random word 1 from random_get(16)
  ;; [32..48] random word 2 from random_get(16)
  ;; [48..64] (env_count << 32) | env_buf_size from environ_sizes_get
  ;; [64..80] (prestat_errno << 32) | fd_read_errno
  (func (export "probe_syscalls") (result i32)
    (local $out i64)
    (local $prestat_err i32)
    (local $read_err i32)

    (drop (call $clock_time_get (i32.const 0) (i64.const 0) (i32.const 0)))
    (drop (call $random_get (i32.const 8) (i32.const 16)))
    (i32.store (i32.const 24) (i32.const 99))
    (i32.store (i32.const 28) (i32.const 99))
    (drop (call $environ_sizes_get (i32.const 24) (i32.const 28)))
    (local.set $prestat_err (call $fd_prestat_get (i32.const 3) (i32.const 64)))
    (local.set $read_err (call $fd_read (i32.const 3) (i32.const 64) (i32.const 1) (i32.const 96)))

    (local.set $out (call $alloc (i64.const 80)))
    (call $write_u64_hex (local.get $out) (i64.load (i32.const 0)))
    (call $write_u64_hex (i64.add (local.get $out) (i64.const 16)) (i64.load (i32.const 8)))
    (call $write_u64_hex (i64.add (local.get $out) (i64.const 32)) (i64.load (i32.const 16)))
    (call $write_u64_hex (i64.add (local.get $out) (i64.const 48))
      (i64.or
        (i64.shl (i64.extend_i32_u (i32.load (i32.const 24))) (i64.const 32))
        (i64.extend_i32_u (i32.load (i32.const 28)))))
    (call $write_u64_hex (i64.add (local.get $out) (i64.const 64))
      (i64.or
        (i64.shl (i64.extend_i32_u (local.get $prestat_err)) (i64.const 32))
        (i64.extend_i32_u (local.get $read_err))))
    (call $output_set (local.get $out) (i64.const 80))
    (i32.const 0)
  )

  (func (export "trigger_exit") (result i32)
    (call $proc_exit (i32.const 42))
    (i32.const 0)
  )
)
