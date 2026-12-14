//! Decodes a DTS core stream frame by frame through oxideav-dts's registry decoder and writes the planar S32 samples as interleaved little-endian 32-bit integers (the LFE channel last,
//! as the decoder delivers it): oxideav_dts_pcm <in.dts> <out.s32>. Prints one JSON line: the sample rate of the first frame, the channels, the samples a channel, the frames and the errors.
use oxideav_core::{CodecId, CodecParameters, Frame, Packet, TimeBase};
use oxideav_dts::iter_frames;
use std::io::Write;

fn main() {
    let path = std::env::args().nth(1).unwrap();
    let out = std::env::args().nth(2).unwrap();
    let data = std::fs::read(&path).unwrap();
    let mut decoder = oxideav_dts::make_decoder(&CodecParameters::audio(CodecId::new("dts"))).unwrap();
    let mut file = std::fs::File::create(&out).unwrap();
    let (mut rate, mut channels, mut samples, mut frames, mut errors) = (0u32, 0usize, 0usize, 0usize, 0usize);
    let mut first_error = String::new();
    for view in iter_frames(&data) {
        let Ok(view) = view else { errors += 1; continue };
        if rate == 0 {
            rate = view.header.sample_rate_hz().unwrap_or(0);
        }
        let packet = Packet::new(0, TimeBase::new(1, 48_000), view.data.to_vec());
        if let Err(e) = decoder.send_packet(&packet) {
            errors += 1;
            if first_error.is_empty() { first_error = e.to_string(); }
            continue;
        }
        while let Ok(frame) = decoder.receive_frame() {
            if let Frame::Audio(a) = frame {
                frames += 1;
                channels = a.data.len();
                let n = a.data.iter().map(|plane| plane.len() / 4).min().unwrap();
                samples += n;
                let mut bytes = Vec::with_capacity(n * channels * 4);
                for i in 0..n {
                    for plane in &a.data {
                        bytes.extend_from_slice(&plane[i * 4..i * 4 + 4]);
                    }
                }
                file.write_all(&bytes).unwrap();
            }
        }
    }
    println!("{{\"rate\":{rate},\"channels\":{channels},\"samples\":{samples},\"frames\":{frames},\"errors\":{errors},\"firstError\":{:?}}}", first_error);
}
