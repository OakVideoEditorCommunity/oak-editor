# Proxy media

In the Project panel or Media workspace, press Ctrl+A and right-click any
selected item. Choose **Proxy media → Generate proxy**. Oak counts eligible
videos once, including those inside selected folders. Stills, audio-only
items, sequences, compositions, ready proxies and queued jobs are skipped.

To reuse a file, select one video and choose **Proxy media → Link existing
proxy**. Pick a video with matching frame rate and duration (within one
frame). Check the actual content and starting frame yourself. Matching
timing alone does not identify the shot. The proxy may be lower resolution.
Use **Unlink proxy** to return to the original without deleting the file.
The link stores a file path. Other workstations need access to the same
path or must relink locally. Exports and external proxy audio use the
original source.

Oak tests available H.264 hardware encoders with FFmpeg. With a usable
encoder it requests automatic hardware decoding. Scaling uses FFmpeg's
scale filter. If hardware transcoding fails, Oak retries once with software
decoding and libx264. Cancelling a job also cancels retries.
