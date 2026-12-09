import React from 'react';
import { MainLayout } from '../components/common/Layout/MainLayout';

const EFFECTIVE_DATE = 'December 9, 2026';

export default function PrivacyPage() {
  return (
    <MainLayout>
      <div className="privacy-stack">
        <section className="glass-card privacy-policy">
          <h1 className="panel-title">WiseRavenShare Privacy Policy</h1>
          <p>
            <strong>Effective date:</strong> {EFFECTIVE_DATE}
          </p>
          <p>
            This Privacy Policy explains how WiseRavenShare and NuRavenCorpLLM collect, use, store,
            and share information when you use our web application, AI assistant features, and related services.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>1. Information We Collect</h2>
          <p>We may collect:</p>
          <ul>
            <li>
              <strong>Account data:</strong> name, email address, login metadata, and authentication identifiers.
            </li>
            <li>
              <strong>User content:</strong> prompts, messages, uploaded files, and feedback you submit.
            </li>
            <li>
              <strong>Technical data:</strong> IP address, browser type, device data, cookies, and usage analytics.
            </li>
            <li>
              <strong>Diagnostics:</strong> logs used for security monitoring, performance, and troubleshooting.
            </li>
          </ul>
        </section>

        <section className="glass-card privacy-policy">
          <h2>2. How We Use Information</h2>
          <ul>
            <li>To provide, maintain, and improve WiseRavenShare services.</li>
            <li>To process AI requests and return responses.</li>
            <li>To authenticate users and protect accounts from abuse.</li>
            <li>To monitor reliability, detect fraud, and enforce platform policies.</li>
            <li>To communicate service updates, support messages, and compliance notices.</li>
          </ul>
        </section>

        <section className="glass-card privacy-policy">
          <h2>3. Legal Bases and Consent</h2>
          <p>
            We process personal data where permitted by applicable law, including consent, contract performance,
            legitimate interests (such as service security and product improvement), and legal obligations.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>4. Sharing and Disclosure</h2>
          <p>
            We do <strong>not</strong> sell personal information. We may share information only as needed with:
          </p>
          <ul>
            <li>Service providers that host infrastructure, analytics, authentication, and AI operations.</li>
            <li>Affiliated entities operating integrated NuRaven ecosystem services.</li>
            <li>Authorities or legal parties when required by law or to protect safety and rights.</li>
          </ul>
        </section>

        <section className="glass-card privacy-policy">
          <h2>5. Data Retention</h2>
          <p>
            We retain personal data only as long as needed for service delivery, security, legal compliance,
            dispute resolution, and legitimate business purposes. Retention periods may vary by data type.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>6. Cookies and Similar Technologies</h2>
          <p>
            We use cookies and similar technologies for session management, authentication, preferences, analytics,
            and security. You can manage cookies through browser settings, but disabling them may reduce functionality.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>7. Security</h2>
          <p>
            We use administrative, technical, and organizational safeguards designed to protect personal information.
            No method of internet transmission or storage is fully secure, but we continuously monitor and improve our controls.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>8. Your Privacy Rights</h2>
          <p>Depending on your jurisdiction, you may have rights to:</p>
          <ul>
            <li>Access, correct, or delete your personal data.</li>
            <li>Object to or restrict certain processing.</li>
            <li>Request portability of eligible data.</li>
            <li>Withdraw consent where processing is consent-based.</li>
          </ul>
          <p>
            To exercise rights, contact us using the information below. We may verify identity before fulfilling requests.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>9. Children&apos;s Privacy</h2>
          <p>
            WiseRavenShare is not directed to children under 13 (or higher age where required by local law),
            and we do not knowingly collect personal information from children without appropriate authorization.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>10. International Data Transfers</h2>
          <p>
            Your information may be processed in countries other than where you reside. Where required,
            we apply contractual and organizational safeguards for cross-border transfers.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>11. Changes to This Policy</h2>
          <p>
            We may update this Privacy Policy from time to time. Material changes will be posted on this page
            with an updated effective date.
          </p>
        </section>

        <section className="glass-card privacy-policy">
          <h2>12. Contact</h2>
          <p>
            For privacy requests or questions, contact:
          </p>
          <p>
            <strong>NuRavenCorp Privacy Team</strong>
            <br />
            Email: <a href="mailto:privacy@wiseravenshare.com">privacy@wiseravenshare.com</a>
            <br />
            Website: <a href="https://wiseravenshare.com/Privacy">https://wiseravenshare.com/Privacy</a>
          </p>
        </section>
      </div>
    </MainLayout>
  );
}
