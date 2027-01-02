use crate::DatasetServer;
use serde_json::{Value, json};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::PathBuf;

fn answer(request: &[u8]) -> Value {
    let run = || -> Result<Value, String> {
        let request: Value = serde_json::from_slice(request).map_err(|e| format!("Invalid request: {e}"))?;
        let text = |key: &str| request.get(key).and_then(|v| v.as_str()).unwrap_or("").trim().to_string();
        let server = DatasetServer { marketplace_root: PathBuf::from(text("marketplaceRoot")), default_dataset: None };
        server.dispatch(&text("op"), request.get("payload").unwrap_or(&json!({})))
    };
    match catch_unwind(AssertUnwindSafe(run)) {
        Ok(Ok(value)) => json!({ "ok": true, "value": value }),
        Ok(Err(message)) => json!({ "ok": false, "message": message }),
        Err(_) => json!({ "ok": false, "message": "The dataset tool stopped on an internal error." }),
    }
}

/// Answers one JSON request: { marketplaceRoot, op, payload }. Free the reply with ar_dataset_free.
///
/// # Safety
/// `request` must hold `length` readable bytes and `reply_length` must be writable.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_dataset_call(request: *const u8, length: usize, reply_length: *mut usize) -> *mut u8 {
    let request = unsafe { std::slice::from_raw_parts(request, length) };
    let reply = answer(request).to_string().into_bytes().into_boxed_slice();
    unsafe { *reply_length = reply.len() };
    Box::into_raw(reply).cast()
}

/// # Safety
/// `reply` and `length` must come from one ar_dataset_call, once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_dataset_free(reply: *mut u8, length: usize) {
    drop(unsafe { Box::from_raw(std::ptr::slice_from_raw_parts_mut(reply, length)) });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn answers_and_errors_cross_the_library_boundary() {
        let call = |request: &str| unsafe {
            let mut length = 0;
            let reply = ar_dataset_call(request.as_ptr(), request.len(), &mut length);
            let value: Value = serde_json::from_slice(std::slice::from_raw_parts(reply, length)).unwrap();
            ar_dataset_free(reply, length);
            value
        };
        assert_eq!(call(r#"{"marketplaceRoot":"","op":"schemas","payload":{}}"#)["ok"], true);
        assert_eq!(call(r#"{"op":"erase","payload":{}}"#)["message"], "Unknown operation 'erase'.");
        assert_eq!(call("not json")["ok"], false);
    }
}
