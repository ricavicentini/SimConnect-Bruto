const frame = '#607288';
const metal = '#263344';
const hinge = '#a6b4c5';
const muted = '#495970';
const green = '#68dfa3';
const amber = '#f0b95d';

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

class GearIndicator extends HTMLElement {
    #context;
    #positions;

    connectedCallback() {
        if (this.#context) return;
        this.setAttribute('role', 'img');
        this.#context = canvasFor(this, 520, 142);
        this.value = null;
    }

    set value(values) {
        const positions = [0, 1, 2].map(index => Number.isFinite(values?.[index])
            ? Math.max(0, Math.min(1, values[index])) : null);
        if (!this.#context || positions.every((position, index) => position === this.#positions?.[index])) return;
        this.#positions = positions;
        const states = positions.map(gearState);
        this.setAttribute('aria-label', `Trem de pouso, esquerdo ${states[0].name}, dianteiro ${states[1].name}, direito ${states[2].name}`);
        this.#context.clearRect(0, 0, 520, 142);
        drawAirframe(this.#context);
        const mounts = [[175, 62, 34], [260, 71, 32], [345, 62, -34]];
        for (let index = 0; index < mounts.length; index++) {
            drawGear(this.#context, mounts[index], positions[index], states[index].color);
        }
    }
}

customElements.define('trim-indicator', TrimIndicator);
customElements.define('gear-indicator', GearIndicator);
