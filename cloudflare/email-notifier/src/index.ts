export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const response = await env.EMAIL.send({
      to: "arnold308531@outlook.com",
      from: "welcome@support.wiseravenshare.com",
      subject: "Welcome to our service!",
      html: "<h1>Welcome!</h1><p>Thanks for signing up.</p>",
      text: "Welcome! Thanks for signing up.",
    });

    return new Response(`Email sent: ${response.messageId}`);
  },
};

interface Env {
  EMAIL: {
    send(input: {
      from: string;
      to: string;
      subject: string;
      text: string;
      html?: string;
      replyTo?: string;
    }): Promise<{ messageId?: string }>;
  };
}
