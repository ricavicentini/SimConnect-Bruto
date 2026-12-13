const modes = document.querySelectorAll('[data-ap-mode]');
const targets = [...document.querySelectorAll('[data-ap-target]')].map(form => ({
    form,
    input: form.querySelector('input'),
    dial: form.querySelector('.autopilot-dial'),
    buttons: form.querySelectorAll('[data-turn]'),
    detent: Number(form.dataset.detent),
    angle: 0,
    editing: false,
    wheelDelta: 0,
    lastWheel: 0,
    preview: null
}));
const status = document.querySelector('#autopilot-status');
const pending = new Map();
let autopilot = null;
let sending = false;
let message = '';
let timer = null;
let connectionMessage = '';

export function renderAutopilot(state, waitingMessage = 'Aguardando dados do piloto automático…') {
    autopilot = state ?? null;
    connectionMessage = waitingMessage;
    if (!autopilot?.available) {
        clearTimeout(timer);
        timer = null;
        pending.clear();
        message = '';
        for (const target of targets) {
            target.preview = null;
            target.editing = false;
        }
    }
    renderControls();
}

function renderControls() {
    const available = autopilot?.available === true;
    for (const button of modes) {
        const active = autopilot?.[button.dataset.apMode];
        button.disabled = !available || typeof active !== 'boolean' || sending;
        button.setAttribute('aria-pressed', String(available && active === true));
    }
    for (const target of targets) {
        const value = autopilot?.[target.form.dataset.apReading];
        const hasValue = available && Number.isFinite(value);
        target.input.disabled = !hasValue;
        for (const button of target.buttons) button.disabled = !hasValue;

        const preview = target.preview;
        if (preview && (Date.now() >= preview.expires || (preview.confirming && Math.round(value) === preview.value))) {
            target.preview = null;
        }
        if (!target.editing) {
            const reading = hasValue ? String(target.preview?.value ?? Math.round(value)) : '';
            if (target.input.value !== reading) target.input.value = reading;
        }
    }

    const text = sending ? 'Enviando…' : available ? message
        : autopilot ? 'Piloto automático indisponível nesta aeronave.' : connectionMessage;
    if (status.textContent !== text) status.textContent = text;
}

async function send(control, command) {
    if (sending || !autopilot?.available) return false;
    sending = true;
    renderControls();
    try {
        const response = await fetch(`/api/autopilot/${control}`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(command)
        });
        const result = await response.json();
        message = result.message;
        return response.ok;
    } catch {
        message = 'Não foi possível enviar o comando ao simulador.';
        return false;
    } finally {
        sending = false;
        renderControls();
        if (pending.size && timer === null) scheduleTargets(0);
    }
}

function scheduleTargets(delay) {
    if (timer !== null && delay !== 0) return;
    clearTimeout(timer);
    timer = setTimeout(flushTarget, delay);
}

async function flushTarget() {
    timer = null;
    if (sending || pending.size === 0) return;
    const [target, adjustment] = pending.entries().next().value;
    pending.delete(target);
    const sent = await send(target.form.dataset.apTarget, { value: adjustment.value });
    if (target.preview === adjustment) {
        if (sent) {
            adjustment.confirming = true;
            adjustment.expires = Date.now() + 1500;
        } else {
            target.preview = null;
        }
        renderControls();
    }
}

function queueTarget(target, value, delay) {
    const adjustment = { value, confirming: false, expires: Infinity };
    target.editing = false;
    target.preview = adjustment;
    pending.set(target, adjustment);
    renderControls();
    scheduleTargets(delay);
}

function turn(target, direction) {
    if (target.input.disabled) return;
    const typed = target.input.valueAsNumber;
    const current = target.editing && target.input.validity.valid ? typed
        : target.preview?.value ?? Math.round(autopilot[target.form.dataset.apReading]);
    const min = Number(target.input.min);
    const max = Number(target.input.max);
    const next = current + direction * target.detent;
    const range = max - min + 1;
    const value = target.form.hasAttribute('data-wrap')
        ? ((next - min) % range + range) % range + min
        : Math.min(max, Math.max(min, next));
    if (value === current) return;
    target.angle += direction * 24;
    target.dial.style.setProperty('--dial-angle', `${target.angle}deg`);
    queueTarget(target, value, 150);
}

for (const button of modes) {
    button.addEventListener('click', () => {
        const control = button.dataset.apMode;
        send(control, { enabled: !autopilot?.[control] });
    });
}

for (const target of targets) {
    const { form, input, dial, buttons } = target;
    for (const button of buttons) {
        button.addEventListener('click', () => turn(target, Number(button.dataset.turn)));
    }

    const onWheel = event => {
        if (event.ctrlKey || event.deltaY === 0 || input.disabled) return;
        event.preventDefault();
        const direction = -Math.sign(event.deltaY);
        const now = performance.now();
        if (now - target.lastWheel > 180 || Math.sign(target.wheelDelta) !== Math.sign(event.deltaY)) {
            target.wheelDelta = 0;
        }
        target.lastWheel = now;
        target.wheelDelta += event.deltaY;
        if (event.deltaMode === WheelEvent.DOM_DELTA_PIXEL && Math.abs(target.wheelDelta) < 30) return;
        target.wheelDelta = 0;
        turn(target, direction);
    };
    dial.addEventListener('wheel', onWheel, { passive: false });
    input.addEventListener('wheel', onWheel, { passive: false });

    input.addEventListener('input', () => { target.editing = true; });
    input.addEventListener('blur', () => {
        target.editing = false;
        renderControls();
    });
    input.addEventListener('keydown', event => {
        if (event.key === 'ArrowUp' || event.key === 'ArrowDown') {
            event.preventDefault();
            turn(target, event.key === 'ArrowUp' ? 1 : -1);
        }
    });
    form.addEventListener('submit', event => {
        event.preventDefault();
        if (input.disabled || !form.reportValidity()) return;
        queueTarget(target, input.valueAsNumber, 0);
    });
}
