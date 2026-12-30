import { Tooltip } from "radix-ui";
import { createRoot } from "react-dom/client";
import App from "./App.tsx";
import { connect } from "./bridge.ts";
import { reportErrors } from "./components/Guard.tsx";
import { initUi } from "./ui.ts";
import "./styles/theme.css";
import "./styles/kit.css";
import "./styles/layout.css";
import "./styles/pages.css";

reportErrors();
initUi();
connect();
createRoot(document.getElementById("root")!).render(
  <Tooltip.Provider delayDuration={250}>
    <App />
  </Tooltip.Provider>,
);
