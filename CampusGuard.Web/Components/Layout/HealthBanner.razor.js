// OPS-2c health banner chime: a short tone pair through Web Audio (no audio file).
// Browsers play sound only after the user interacted with the page; until then the
// chime is silently skipped. The mute choice lives in sessionStorage (this tab).
const mutedKey = 'campusguard.healthChimeMuted';
let audio;

export function isMuted() {
    try {
        return sessionStorage.getItem(mutedKey) === '1';
    } catch {
        return false;
    }
}

export function setMuted(muted) {
    try {
        sessionStorage.setItem(mutedKey, muted ? '1' : '0');
    } catch {
        // Storage unavailable: the choice lasts until the page reloads.
    }
}

export function chime(critical) {
    try {
        const AudioContextType = window.AudioContext || window.webkitAudioContext;
        if (!AudioContextType) {
            return;
        }
        audio = audio || new AudioContextType();
        if (audio.state === 'suspended') {
            audio.resume();
        }
        const tones = critical ? [880, 660, 880] : [660, 880];
        let start = audio.currentTime;
        for (const frequency of tones) {
            const oscillator = audio.createOscillator();
            const gain = audio.createGain();
            oscillator.type = 'sine';
            oscillator.frequency.value = frequency;
            gain.gain.setValueAtTime(0.0001, start);
            gain.gain.exponentialRampToValueAtTime(0.2, start + 0.02);
            gain.gain.exponentialRampToValueAtTime(0.0001, start + 0.25);
            oscillator.connect(gain);
            gain.connect(audio.destination);
            oscillator.start(start);
            oscillator.stop(start + 0.26);
            start += 0.3;
        }
    } catch {
        // No sound is not an error: the banner is the signal.
    }
}
