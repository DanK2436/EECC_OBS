//! Envoi de fichiers, avec reprise partielle (« Range ») pour l'avance rapide.

use bytes::Bytes;
use futures_util::stream;
use http_body_util::{combinators::UnsyncBoxBody, BodyExt, Empty, Full, StreamBody};
use hyper::body::Frame;
use hyper::{header, Method, Response, StatusCode};
use std::io;
use std::path::Path;
use tokio::io::{AsyncReadExt, AsyncSeekExt};

pub type Body = UnsyncBoxBody<Bytes, io::Error>;

pub fn full(data: impl Into<Bytes>) -> Body {
    Full::new(data.into()).map_err(|never| match never {}).boxed_unsync()
}

pub fn empty() -> Body {
    Empty::new().map_err(|never| match never {}).boxed_unsync()
}

pub fn text(status: StatusCode, message: &'static str) -> Response<Body> {
    let mut response = Response::new(full(message));
    *response.status_mut() = status;
    response.headers_mut().insert(header::CONTENT_TYPE, header::HeaderValue::from_static("text/plain; charset=utf-8"));
    response
}

pub fn json(status: StatusCode, value: &serde_json::Value) -> Response<Body> {
    let mut response = Response::new(full(value.to_string()));
    *response.status_mut() = status;
    response.headers_mut().insert(header::CONTENT_TYPE, header::HeaderValue::from_static("application/json"));
    response
}

#[derive(Debug, PartialEq)]
pub enum Range {
    Whole,
    Part(u64, u64),
    Impossible,
}

pub fn parse_range(value: Option<&str>, len: u64) -> Range {
    let Some(spec) = value.and_then(|v| v.strip_prefix("bytes=")) else { return Range::Whole };
    // Plusieurs plages à la fois : on renvoie le fichier entier, ce qui est permis.
    let Some((first, last)) = spec.split_once('-') else { return Range::Whole };
    if spec.contains(',') {
        return Range::Whole;
    }
    let (start, end) = match (first.trim().parse::<u64>(), last.trim().parse::<u64>()) {
        (Ok(a), Ok(b)) => (a, b.min(len.saturating_sub(1))),
        (Ok(a), Err(_)) if last.trim().is_empty() => (a, len.saturating_sub(1)),
        (Err(_), Ok(n)) if first.trim().is_empty() => {
            if n == 0 {
                return Range::Impossible;
            }
            (len.saturating_sub(n), len.saturating_sub(1))
        }
        _ => return Range::Whole,
    };
    if len == 0 || start >= len || start > end {
        return Range::Impossible;
    }
    Range::Part(start, end)
}

fn stream_file(file: tokio::fs::File, length: u64) -> Body {
    let chunks = stream::unfold((file, length), |(mut file, left)| async move {
        if left == 0 {
            return None;
        }
        let mut buffer = vec![0u8; left.min(64 * 1024) as usize];
        match file.read(&mut buffer).await {
            Ok(0) => Some((Err(io::Error::from(io::ErrorKind::UnexpectedEof)), (file, 0))),
            Ok(n) => {
                buffer.truncate(n);
                Some((Ok(Frame::data(Bytes::from(buffer))), (file, left - n as u64)))
            }
            Err(error) => Some((Err(error), (file, 0))),
        }
    });
    StreamBody::new(chunks).boxed_unsync()
}

pub async fn send(path: &Path, method: &Method, range: Option<&str>, kind: &str, cache: &str) -> Response<Body> {
    let missing = || text(StatusCode::NOT_FOUND, "Not found");
    if method != Method::GET && method != Method::HEAD {
        return text(StatusCode::METHOD_NOT_ALLOWED, "Method not allowed");
    }
    let Ok(mut file) = tokio::fs::File::open(path).await else { return missing() };
    let Ok(meta) = file.metadata().await else { return missing() };
    if !meta.is_file() {
        return missing();
    }
    let len = meta.len();
    let (status, start, count, content_range) = match parse_range(range, len) {
        Range::Whole => (StatusCode::OK, 0, len, None),
        Range::Part(a, b) => (StatusCode::PARTIAL_CONTENT, a, b - a + 1, Some(format!("bytes {a}-{b}/{len}"))),
        Range::Impossible => {
            let mut response = text(StatusCode::RANGE_NOT_SATISFIABLE, "Range not satisfiable");
            if let Ok(value) = header::HeaderValue::from_str(&format!("bytes */{len}")) {
                response.headers_mut().insert(header::CONTENT_RANGE, value);
            }
            return response;
        }
    };
    if start > 0 && file.seek(io::SeekFrom::Start(start)).await.is_err() {
        return missing();
    }
    let body = if method == Method::HEAD { empty() } else { stream_file(file, count) };
    let mut response = Response::new(body);
    *response.status_mut() = status;
    let headers = response.headers_mut();
    for (name, value) in [
        (header::CONTENT_TYPE, kind.to_owned()),
        (header::CONTENT_LENGTH, count.to_string()),
        (header::ACCEPT_RANGES, "bytes".to_owned()),
        (header::CACHE_CONTROL, cache.to_owned()),
    ] {
        if let Ok(value) = header::HeaderValue::from_str(&value) {
            headers.insert(name, value);
        }
    }
    if let Some(value) = content_range.and_then(|v| header::HeaderValue::from_str(&v).ok()) {
        headers.insert(header::CONTENT_RANGE, value);
    }
    response
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ranges() {
        assert_eq!(parse_range(None, 10), Range::Whole);
        assert_eq!(parse_range(Some("bytes=2-5"), 10), Range::Part(2, 5));
        assert_eq!(parse_range(Some("bytes=5-"), 10), Range::Part(5, 9));
        assert_eq!(parse_range(Some("bytes=-3"), 10), Range::Part(7, 9));
        assert_eq!(parse_range(Some("bytes=0-999"), 10), Range::Part(0, 9));
        assert_eq!(parse_range(Some("bytes=10-"), 10), Range::Impossible);
        assert_eq!(parse_range(Some("bytes=a-b"), 10), Range::Whole);
    }
}
