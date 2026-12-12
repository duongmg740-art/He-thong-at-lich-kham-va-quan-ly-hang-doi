const doctorSelect = document.querySelector("#staff-doctor");
const dateInput = document.querySelector("#staff-date");
const message = document.querySelector("#staff-message");
const queueList = document.querySelector("#staff-queue-list");
const callNextButton = document.querySelector("#call-next");
const completeButton = document.querySelector("#complete-current");

const today = new Date();
const localDate = (date) => {
  const offset = date.getTimezoneOffset() * 60_000;
  return new Date(date.getTime() - offset).toISOString().slice(0, 10);
};
dateInput.value = localDate(today);

async function requestJson(url, options) {
  const response = await fetch(url, options);
  const data = response.status === 204 ? null : await response.json();
  if (!response.ok) {
    throw new Error(data?.message || "Không thể hoàn tất yêu cầu. Vui lòng thử lại.");
  }
  return data;
}

function showMessage(text, isError = false) {
  message.textContent = text;
  message.classList.toggle("error", isError);
}

function renderWaitingList(waiting) {
  queueList.replaceChildren();
  document.querySelector("#staff-waiting-count").textContent = waiting.length;
  if (!waiting.length) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = "Hiện không có bệnh nhân đang chờ.";
    queueList.append(empty);
    return;
  }

  for (const appointment of waiting) {
    const row = document.createElement("article");
    row.className = "staff-queue-entry";
    const number = document.createElement("strong");
    number.className = "queue-entry-number";
    number.textContent = appointment.queueNumber ?? "—";
    const details = document.createElement("div");
    const patientName = document.createElement("strong");
    patientName.textContent = appointment.patientName;
    const phone = document.createElement("small");
    phone.textContent = appointment.phone;
    details.append(patientName, phone);
    const time = document.createElement("span");
    time.className = "staff-appointment-time";
    time.textContent = new Date(appointment.startsAt).toLocaleTimeString("vi-VN", {
      hour: "2-digit",
      minute: "2-digit"
    });
    row.append(number, details, time);
    queueList.append(row);
  }
}

async function loadQueue() {
  const doctorId = doctorSelect.value;
  const date = dateInput.value;
  if (!doctorId || !date) return;

  showMessage("");
  const queue = await requestJson(
    `/staff/queues/${doctorId}?date=${encodeURIComponent(date)}`
  );
  document.querySelector("#staff-serving-number").textContent =
    queue.serving?.queueNumber ?? "—";
  document.querySelector("#staff-serving-patient").textContent = queue.serving
    ? `${queue.serving.patientName} · ${queue.serving.phone}`
    : "Chưa có bệnh nhân đang khám.";
  completeButton.disabled = !queue.serving;
  renderWaitingList(queue.waiting);
}

async function loadDoctors() {
  const doctors = await requestJson("/doctors");
  doctorSelect.replaceChildren(new Option("Chọn bác sĩ", ""));
  for (const doctor of doctors) {
    doctorSelect.add(new Option(`${doctor.name} · ${doctor.specialty}`, doctor.id));
  }
  if (doctors.length) {
    doctorSelect.value = String(doctors[0].id);
    await loadQueue();
  }
}

async function performQueueAction(action) {
  const doctorId = doctorSelect.value;
  if (!doctorId) {
    showMessage("Hãy chọn bác sĩ trước.", true);
    return;
  }

  const date = encodeURIComponent(dateInput.value);
  try {
    const result = await requestJson(
      `/queues/${doctorId}/${action}?date=${date}`,
      { method: "POST" }
    );
    showMessage(action === "next"
      ? `Đã gọi lượt ${result.queueNumber}.`
      : `Đã kết thúc lượt ${result.queueNumber}.`);
    await loadQueue();
  } catch (error) {
    showMessage(error.message, true);
  }
}

document.querySelector("#refresh-queue").addEventListener("click", () => {
  loadQueue().catch((error) => showMessage(error.message, true));
});
doctorSelect.addEventListener("change", () => {
  loadQueue().catch((error) => showMessage(error.message, true));
});
dateInput.addEventListener("change", () => {
  loadQueue().catch((error) => showMessage(error.message, true));
});
callNextButton.addEventListener("click", () => performQueueAction("next"));
completeButton.addEventListener("click", () => performQueueAction("complete"));

loadDoctors().catch((error) => showMessage(error.message, true));
