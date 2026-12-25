import { dotnet } from './_framework/dotnet.js'

const runtime = await dotnet
  .withApplicationArguments(...[])
  .create();

// The design's sound (BrowserSound): each block of samples plays right after the one before it.
let audio = null;
let soundEnd = 0;
let playing = [];

// The computer's microphone, once the browser's user allows it.
let ears = null;
let microphone = null;
let heard = [];
let refusal = '';

async function listen(rate) {
  const context = ears = new AudioContext({ sampleRate: rate });
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    if (context !== ears) { // the design was stopped while the browser asked
      stream.getTracks().forEach(track => track.stop());
      return;
    }
    microphone = stream;
    const taps = context.createScriptProcessor(1024, 1, 1);
    taps.onaudioprocess = (event) => {
      if (heard.length > 2 * rate) heard = [];
      for (const sample of event.inputBuffer.getChannelData(0)) heard.push(sample);
    };
    context.createMediaStreamSource(stream).connect(taps);
    taps.connect(context.destination);
  } catch (problem) {
    if (context === ears) refusal = `The browser did not open it (${problem.name}).`;
  }
}

// The computer's camera, once the browser's user allows it: a video that is never shown, and a canvas to read its pictures from.
let eye = null;
let eyeRefusal = '';
let eyeWidth = 0;

async function look() {
  const video = document.createElement('video');
  const mine = eye = { video, stream: null, canvas: document.createElement('canvas'), seen: -1 };
  video.muted = video.playsInline = true;
  try {
    mine.stream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 640 }, height: { ideal: 480 } } });
    if (mine !== eye) { // the design was stopped while the browser asked
      mine.stream.getTracks().forEach(track => track.stop());
      return;
    }
    video.srcObject = mine.stream;
    await video.play();
  } catch (problem) {
    if (mine === eye) eyeRefusal = `The browser did not open it (${problem.name}).`;
  }
}

// Local storage for the work kept between visits and a crash's report (BrowserWorkStore). Storage can be full or
// blocked (some private windows), so a refused write returns false instead of failing.
runtime.setModuleImports('main.js', {
  storage: {
    get: (key) => {
      try { return localStorage.getItem(key); } catch { return null; }
    },
    set: (key, value) => {
      try { localStorage.setItem(key, value); return true; } catch { return false; }
    },
  },
  camera: {
    open: () => {
      eyeRefusal = '';
      eyeWidth = 0;
      look();
    },
    newest: () => {
      const video = eye?.video;
      if (!video || !video.videoWidth || video.currentTime === eye.seen) return new Uint8Array(0);
      eye.seen = video.currentTime;
      eyeWidth = eye.canvas.width = video.videoWidth;
      eye.canvas.height = video.videoHeight;
      const context = eye.canvas.getContext('2d', { willReadFrequently: true });
      context.drawImage(video, 0, 0);
      return new Uint8Array(context.getImageData(0, 0, eyeWidth, eye.canvas.height).data.buffer);
    },
    width: () => eyeWidth,
    refusal: () => eyeRefusal,
    close: () => {
      eye?.stream?.getTracks().forEach(track => track.stop());
      eye = null;
    },
  },
  sound: {
    play: (view, rate) => {
      audio ??= new AudioContext();
      if ('running' !== audio.state) audio.resume();
      const samples = view.slice();
      const buffer = audio.createBuffer(1, samples.length, rate);
      buffer.getChannelData(0).set(samples);
      const source = audio.createBufferSource();
      source.buffer = buffer;
      source.connect(audio.destination);
      soundEnd = Math.max(soundEnd, audio.currentTime);
      source.start(soundEnd);
      soundEnd += buffer.duration;
      playing.push(source);
      source.onended = () => { playing = playing.filter(other => other !== source); };
    },
    queued: () => null === audio ? 0 : Math.max(0, soundEnd - audio.currentTime),
    stop: () => {
      for (const source of playing) source.stop();
      playing = [];
      soundEnd = 0;
    },
    listen: (rate) => {
      heard = [];
      refusal = '';
      listen(rate);
    },
    heard: () => {
      const samples = heard;
      heard = [];
      return samples;
    },
    refusal: () => refusal,
    stopListening: () => {
      microphone?.getTracks().forEach(track => track.stop());
      ears?.close();
      microphone = ears = null;
    },
  },
});

await runtime.runMain();
