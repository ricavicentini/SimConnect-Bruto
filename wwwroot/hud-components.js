const frame = '#607288';
const metal = '#263344';
const hinge = '#a6b4c5';
const muted = '#495970';
const green = '#68dfa3';
const amber = '#f0b95d';
const landingLightColor = '#f6dda2';
const taxiLightColor = '#96d7fb';
const navRed = '#ff6c72';
const strobeWhite = '#f2f6ff';

function canvasFor(element, width, height) {
    const canvas = document.createElement('canvas');
    canvas.width = width * 2;
    canvas.height = height * 2;
    canvas.setAttribute('aria-hidden', 'true');
    element.append(canvas);
    const context = canvas.getContext('2d');
    context.setTransform(2, 0, 0, 2, 0, 0);
    context.lineJoin = 'round';
    context.lineCap = 'round';
    return context;
}

function shape(context, points, stroke, fill, width = 1) {
    context.beginPath();
    context.moveTo(...points[0]);
    for (const point of points.slice(1)) context.lineTo(...point);
    if (fill) {
        context.closePath();
        context.fillStyle = fill;
        context.fill();
    }
    context.lineWidth = width;
    context.strokeStyle = stroke;
    context.stroke();
}

function circle(context, x, y, radius, fill, stroke = fill) {
    context.beginPath();
    context.arc(x, y, radius, 0, 2 * Math.PI);
    context.lineWidth = 1;
    context.fillStyle = fill;
    context.fill();
    context.strokeStyle = stroke;
    context.stroke();
}

function reference(context, from, to) {
    context.save();
    context.setLineDash([4, 5]);
    shape(context, [from, to], muted);
    context.restore();
}

function surface(context, x, y, angle, points, color) {
    context.save();
    context.translate(x, y);
    context.rotate(angle);
    shape(context, points, color, color + '35', 1.5);
    context.restore();
    circle(context, x, y, 2.5, hinge);
}

const trimViews = {
    rudder: {
        title: 'Rudder trim',
        directions: ['à esquerda', 'à direita'],
        color: '#65d8ac',
        draw(context, ratio, color) {
            reference(context, [160, 10], [160, 116]);
            shape(context, [[159, 18], [166, 25], [171, 61], [149, 61], [154, 25]], frame, metal);
            shape(context, [[155, 28], [154, 52], [166, 52], [164, 30]], muted);
            surface(context, 160, 62, -ratio * 0.48, [[-11, 0], [11, 0], [6, 40], [-6, 40]], color);
        }
    },
    aileron: {
        title: 'Aileron trim',
        directions: ['à esquerda', 'à direita'],
        color: '#68b8f6',
        draw(context, ratio, color) {
            reference(context, [32, 66], [288, 66]);
            shape(context, [[60, 55], [146, 50], [151, 44], [169, 44], [174, 50], [260, 55],
                [258, 65], [174, 69], [169, 76], [151, 76], [146, 69], [62, 65]], frame, metal);
            shape(context, [[154, 52], [166, 52], [169, 58], [166, 63], [154, 63], [151, 58]], muted, '#151e29');
            surface(context, 79, 65, -ratio * 0.5, [[-19, -5], [0, -5], [0, 5], [-29, 5], [-28, 0]], color);
            surface(context, 241, 65, -ratio * 0.5, [[0, -5], [19, -5], [28, 0], [29, 5], [0, 5]], color);
        }
    },
    elevator: {
        title: 'Elevator trim',
        directions: ['para baixo', 'para cima'],
        color: '#c0a6fa',
        draw(context, ratio, color) {
            reference(context, [62, 66], [254, 66]);
            shape(context, [[77, 66], [88, 59], [111, 55], [124, 31], [137, 29], [149, 55], [184, 59],
                [184, 71], [144, 79], [104, 77], [87, 73]], frame, metal);
            shape(context, [[105, 69], [142, 64], [178, 65]], muted);
            surface(context, 184, 66, -ratio * 0.51, [[0, -7], [34, -4], [54, 3], [37, 8], [0, 5]], color);
        }
    }
};

class TrimIndicator extends HTMLElement {
    #context;
    #value;
    #view;

    connectedCallback() {
        if (this.#context) return;
        this.#view = trimViews[this.getAttribute('view')] ?? trimViews.rudder;
        this.style.setProperty('--instrument-color', this.#view.color);
        this.setAttribute('role', 'img');
        this.#context = canvasFor(this, 320, 122);
        const scale = document.createElement('div');
        scale.className = 'instrument-scale';
        scale.setAttribute('aria-hidden', 'true');
        scale.append(document.createElement('i'));
        this.append(scale);
        this.value = null;
    }

    set value(value) {
        const ratio = Number.isFinite(value) ? Math.max(-1, Math.min(1, value)) : null;
        if (!this.#context || this.#value === ratio) return;
        this.#value = ratio;
        this.dataset.available = String(ratio !== null);
        // Magnify small adjustments around neutral while keeping the full trim range.
        const indication = ratio === null ? 0 : Math.sign(ratio) * Math.sqrt(Math.abs(ratio));
        this.style.setProperty('--trim-position', `${50 + 50 * indication}%`);
        const direction = ratio === null ? 'sem leitura' : ratio === 0 ? 'centralizado'
            : this.#view.directions[ratio < 0 ? 0 : 1];
        this.setAttribute('aria-label', `${this.#view.title}, ${direction}`);
        this.#context.clearRect(0, 0, 320, 122);
        this.#view.draw(this.#context, ratio ?? 0, ratio === null ? muted : this.#view.color);
    }
}

function drawAirframe(context) {
    reference(context, [80, 123], [440, 123]);
    reference(context, [260, 6], [260, 123]);
    shape(context, [[103, 41], [250, 48], [270, 48], [417, 41], [418, 50], [277, 64],
        [243, 64], [102, 50]], frame, metal);
    shape(context, [[226, 32], [250, 33], [255, 14], [266, 14], [271, 33], [294, 32], [294, 37],
        [268, 43], [251, 43], [226, 37]], muted, '#222e3d');
    shape(context, [[244, 43], [249, 33], [260, 29], [271, 33], [276, 43], [277, 60], [269, 71],
        [251, 71], [243, 60]], hinge, '#303f52', 1.2);
    shape(context, [[247, 44], [253, 39], [267, 39], [273, 44], [269, 48], [251, 48]], frame, '#142132');
    shape(context, [[232, 58], [288, 58]], frame);
    circle(context, 260, 58, 4.5, '#202937', hinge);
}

function gearState(value) {
    if (value === null) return { name: 'sem leitura', color: muted };
    if (value <= 0.01) return { name: 'recolhido', color: frame };
    if (value >= 0.99) return { name: 'baixado', color: green };
    return { name: 'em trânsito', color: amber };
}

function drawGear(context, mount, position, color) {
    const [x, y, fold] = mount;
    const angle = (1 - (position ?? 0)) * Math.PI / 2;
    const wheelX = x + Math.sin(angle) * fold;
    const wheelY = y + Math.cos(angle) * (y === 71 ? 36 : 45);
    if (position !== null) {
        shape(context, [[x, y], [wheelX, wheelY]], color, null, 3);
        circle(context, wheelX, wheelY, 8, '#161e2a', color);
        circle(context, wheelX, wheelY, 2.5, color);
    }
    circle(context, x, y, 3, '#182331', color);
}

const beamFixtures = [
    { type: 'landing', x: 200, y: 54, endX: 181, endY: 116, spread: 32, color: landingLightColor },
    { type: 'landing', x: 320, y: 54, endX: 339, endY: 116, spread: 32, color: landingLightColor },
    { type: 'taxi', x: 260, y: 66, endX: 260, endY: 121, spread: 24, color: taxiLightColor }
];

// In a front view, the aircraft's right wing is on the viewer's left.
const navFixtures = [
    { x: 107, y: 45, color: green },
    { x: 413, y: 45, color: navRed }
];

const strobeFixtures = [
    { x: 95, y: 44, color: strobeWhite },
    { x: 425, y: 44, color: strobeWhite }
];

function drawLightBeam(context, { x, y, endX, endY, spread, color }) {
    const beam = context.createLinearGradient(x, y, endX, endY);
    beam.addColorStop(0, color + '60');
    beam.addColorStop(1, color + '08');
    shape(context, [[x - 3, y], [x + 3, y], [endX + spread, endY],
        [endX - spread, endY]], color + '45', beam);
}

function drawLightFixture(context, { x, y, color }, enabled) {
    circle(context, x, y, 5, '#202937', enabled === true ? color : frame);
    circle(context, x, y, 2.5, enabled === true ? color : muted);
}

function drawNavigationLight(context, fixture, enabled) {
    const { x, y, color } = fixture;
    if (enabled) circle(context, x, y, 8, color + '20', color + '45');
    drawLightFixture(context, fixture, enabled);
}

function drawStrobeLight(context, fixture, flashing) {
    const { x, y, color } = fixture;
    if (flashing) {
        circle(context, x, y, 10, color + '24', color + '58');
        for (const [dx, dy] of [[0, 1], [1, 0], [0.7, 0.7], [0.7, -0.7]]) {
            shape(context, [[x - dx * 16, y - dy * 16], [x - dx * 7, y - dy * 7]], color, null, 1.5);
            shape(context, [[x + dx * 7, y + dy * 7], [x + dx * 16, y + dy * 16]], color, null, 1.5);
        }
    }
    circle(context, x, y, 3, flashing ? color : '#202937', flashing ? color : frame);
}

function lightState(value) {
    return value === true ? 'ON' : value === false ? 'OFF' : '—';
}

class GearIndicator extends HTMLElement {
    #context;
    #positions;
    #indications;
    #readouts = {};
    #strobeFlash = false;
    #strobeTimer;

    connectedCallback() {
        if (this.#context) {
            this.#syncStrobe();
            this.#draw();
            return;
        }
        this.setAttribute('role', 'img');
        this.#context = canvasFor(this, 520, 142);
        const readouts = document.createElement('div');
        readouts.className = 'gear-light-readouts';
        readouts.setAttribute('aria-hidden', 'true');
        for (const [type, label] of [['landing', 'LANDING LIGHTS'], ['taxi', 'TAXI LIGHTS'],
            ['nav', 'NAV LIGHTS'], ['strobe', 'STROBES'], ['parking', 'PARKING BRAKE']]) {
            const readout = document.createElement('div');
            readout.className = 'gear-light-readout';
            readout.dataset.light = type;
            const name = document.createElement('span');
            name.textContent = label;
            const state = document.createElement('strong');
            readout.append(name, state);
            readouts.append(readout);
            this.#readouts[type] = state;
        }
        this.append(readouts);
        this.value = null;
    }

    disconnectedCallback() {
        clearTimeout(this.#strobeTimer);
    }

    set value(values) {
        const gear = values?.gear ?? values;
        const positions = [0, 1, 2].map(index => Number.isFinite(gear?.[index])
            ? Math.max(0, Math.min(1, gear[index])) : null);
        const indications = {
            landing: typeof values?.landingLights === 'boolean' ? values.landingLights : null,
            taxi: typeof values?.taxiLights === 'boolean' ? values.taxiLights : null,
            nav: typeof values?.navLights === 'boolean' ? values.navLights : null,
            strobe: typeof values?.strobeLights === 'boolean' ? values.strobeLights : null,
            parking: typeof values?.parkingBrake === 'boolean' ? values.parkingBrake : null
        };
        if (!this.#context || (positions.every((position, index) => position === this.#positions?.[index])
            && Object.entries(indications).every(([type, value]) => value === this.#indications?.[type]))) return;
        const strobeChanged = indications.strobe !== this.#indications?.strobe;
        this.#positions = positions;
        this.#indications = indications;
        if (strobeChanged) this.#syncStrobe();
        const states = positions.map(gearState);
        const describeLight = value => value === null ? 'sem leitura' : value ? 'ligadas' : 'desligadas';
        const parkingState = indications.parking === null ? 'sem leitura' : indications.parking ? 'acionado' : 'liberado';
        this.setAttribute('aria-label', `Trem de pouso, esquerdo ${states[0].name}, dianteiro ${states[1].name}, direito ${states[2].name}. Landing lights ${describeLight(indications.landing)}, taxi lights ${describeLight(indications.taxi)}, nav lights ${describeLight(indications.nav)}, strobes ${describeLight(indications.strobe)}. Freio de estacionamento ${parkingState}.`);
        for (const [type, value] of Object.entries(indications)) {
            const readout = this.#readouts[type];
            readout.textContent = lightState(value);
            readout.parentElement.dataset.state = value === null ? 'unknown' : value ? 'on' : 'off';
        }
        this.#draw();
    }

    #syncStrobe() {
        clearTimeout(this.#strobeTimer);
        this.#strobeFlash = this.#indications.strobe === true;
        if (this.#strobeFlash && this.isConnected && !matchMedia('(prefers-reduced-motion: reduce)').matches)
            this.#scheduleStrobe();
    }

    #scheduleStrobe() {
        this.#strobeTimer = setTimeout(() => {
            this.#strobeFlash = !this.#strobeFlash;
            this.#draw();
            this.#scheduleStrobe();
        }, this.#strobeFlash ? 120 : 880);
    }

    #draw() {
        const positions = this.#positions;
        const lights = this.#indications;
        const states = positions.map(gearState);
        this.#context.clearRect(0, 0, 520, 142);
        for (const fixture of beamFixtures)
            if (lights[fixture.type] === true) drawLightBeam(this.#context, fixture);
        drawAirframe(this.#context);
        const mounts = [[175, 62, 34], [260, 71, 32], [345, 62, -34]];
        for (let index = 0; index < mounts.length; index++) {
            drawGear(this.#context, mounts[index], positions[index], states[index].color);
        }
        for (const fixture of beamFixtures)
            drawLightFixture(this.#context, fixture, lights[fixture.type]);
        for (const fixture of navFixtures)
            drawNavigationLight(this.#context, fixture, lights.nav === true);
        for (const fixture of strobeFixtures)
            drawStrobeLight(this.#context, fixture, this.#strobeFlash);
    }
}

customElements.define('trim-indicator', TrimIndicator);
customElements.define('gear-indicator', GearIndicator);
