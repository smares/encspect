// Encodes a 16-bit stereo PCM WAVE file with oxideav-mp3's encoder (MIT license, https://github.com/OxideAV/oxideav-mp3), copied into the crate's examples folder
// by oxideav_mp3_tool.py: `encode <in.wav> <out.mp3> <kbit/s> <blocks>`, where blocks is "long" (the encoder's default) or "mixed" (force_mixed_blocks_for_testing:
// every granule is a mixed block, at every sampling frequency). Joint stereo with automatic mid/side, and the information frame in front, as the crate's own wav_to_mp3 example writes it.
use oxideav_mp3::Mp3Encoder;

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = std::env::args().collect();
    let bytes = std::fs::read(&args[1])?;
    let rate = u32::from_le_bytes(bytes[24..28].try_into()?);
    let pcm: Vec<i16> = bytes[44..].chunks_exact(2).map(|c| i16::from_le_bytes([c[0], c[1]])).collect();
    let mut encoder = Mp3Encoder::new_joint_stereo_auto(args[3].parse()?, rate)?;
    if args[4] == "mixed" {
        encoder.force_mixed_blocks_for_testing(true)?;
    }
    encoder.enable_info_frame();
    encoder.push_samples(&pcm)?;
    let mut out = Vec::new();
    encoder.finish(&mut out)?;
    std::fs::write(&args[2], out)?;
    Ok(())
}
